//! Private, opt-in 60-second driving measurement. F8 arms the next run.
use std::io::Write;
use std::sync::{OnceLock, atomic::{AtomicBool, Ordering}};
use std::time::{Duration, Instant};

static REQUEST: AtomicBool = AtomicBool::new(false);
pub fn request() { REQUEST.store(true, Ordering::Release); }

pub(crate) fn variant() -> &'static str {
    static WHICH: OnceLock<&'static str> = OnceLock::new();
    WHICH.get_or_init(|| match std::env::var("TEA_DRIVE_CASE").as_deref() {
        Ok("rtx_overlap") => "rtx_overlap",
        _ => "baseline",
    })
}

// Submission counts only. Queue eligibility is not GPU execution time.
use std::sync::atomic::AtomicU64;
static COMPUTE: AtomicU64 = AtomicU64::new(0);
static EARLY: AtomicU64 = AtomicU64::new(0);
static WAITS: AtomicU64 = AtomicU64::new(0);
static FRAME: AtomicU64 = AtomicU64::new(1);
static LAST: AtomicU64 = AtomicU64::new(0);

pub(super) fn compute_batch() {
    COMPUTE.fetch_add(1, Ordering::Relaxed);
    LAST.store(FRAME.load(Ordering::Relaxed), Ordering::Release);
}
pub(super) fn upload_mark() { EARLY.fetch_add(1, Ordering::Relaxed); }
pub(super) fn compute_wait() { WAITS.fetch_add(1, Ordering::Relaxed); }
fn activity() -> [u64;3] {
    [&COMPUTE,&EARLY,&WAITS].map(|v| v.load(Ordering::Relaxed))
}
fn recent(now: u64, last: u64) -> bool {
    last != 0 && now.wrapping_sub(last) <= 2
}
pub(super) fn overlap() -> bool {
    variant() == "rtx_overlap" && crate::queues::async_compute()
        && recent(FRAME.load(Ordering::Relaxed), LAST.load(Ordering::Acquire))
}

#[test]
fn overlap_activity_expires() {
    assert!(!recent(1,0));
    assert!(recent(15,15) && recent(16,15) && recent(17,15));
    assert!(!recent(18,15) && !recent(13,15));
}

fn banner(title: String, message: String) {
    use crate::overlay::{Panel, Row, Band, Span, Tone};
    crate::overlay::show_at_top(Panel { columns: 60, rows: vec![
        Row { band: Band::Title, spans: vec![Span { column: 1, text: title, tone: Tone::Heading }] },
        Row { band: Band::Plain, spans: vec![Span { column: 1, text: message, tone: Tone::Text }] },
    ]});
}

#[derive(Default)]
pub(crate) struct Meter {
    countdown: Option<Instant>,
    start: Option<Instant>,
    done: Option<Instant>,
    rows: Vec<Sample>,
    drained: [u64; 2],
    previous: [u64; 4],
    queues: [u64;3],
}

struct Sample {
    queue_delta: [u64;3], dt: u32, draws: u64, timing: [u64; 9], used: u64, target: u64, budget: u64,
    pressure: u32, fg: u32, rr: bool, totals: [u64; 4], making: u64, edited: bool,
}

impl Meter {
    pub(crate) fn drained(&mut self, draws: u64, indirect: u64) {
        self.drained[0] += draws;
        self.drained[1] += indirect;
    }

    fn counters(&self) -> [u64; 4] {
        let [rr, fallback] = crate::rr::drive_totals();
        [self.drained[0]+crate::draw::dropped_now(), self.drained[1]+crate::list::drive_indirect(), rr, fallback]
    }

    pub(crate) fn frame(&mut self, now: Instant, dt: u32, draws: u64, timing: [u64;9]) {
        FRAME.fetch_add(1,Ordering::Relaxed);
        let trigger = REQUEST.swap(false, Ordering::AcqRel);
        if self.done.is_some_and(|until| now >= until) {
            self.done = None;
            crate::overlay::hide_top();
        }
        if let Some(start) = self.start {
            let counts = self.counters();
            let totals = std::array::from_fn(|i| counts[i].saturating_sub(self.previous[i]));
            self.previous = counts;
            let (used,target,budget) = crate::cardmem::figures().map_or((0,0,0), |f|(f.used,f.target(),f.budget));
            let now_counts = activity();
            let queue_delta = std::array::from_fn(|i| now_counts[i].wrapping_sub(self.queues[i]));
            self.queues = now_counts;
            self.rows.push(Sample { queue_delta, dt, draws, timing, used, target, budget,
                pressure: crate::cardmem::pressure_level(), fg: crate::dlssfg::generated_each(),
                rr: crate::rr::asked(), totals, making: crate::pipeline::making(),
                edited: crate::dlss::transition::active() });
            let duration = now.duration_since(start);
            if duration >= Duration::from_secs(60) {
                self.start = None;
                self.finish(duration);
                self.done = Some(now + Duration::from_secs(9));
            }
        } else if let Some(until) = self.countdown {
            if now >= until {
                self.countdown = None;
                crate::overlay::hide_top();
                self.previous = self.counters();
                self.queues = activity();
                self.start = Some(now);
            }
        } else if trigger && self.done.is_none() && !crate::pipeline::startup_active() {
            self.rows.clear();
            self.rows.reserve(5000);
            self.countdown = Some(now + Duration::from_secs(3));
            banner(format!("BLACK-TEA   /   Drive test   /   {}",variant()),
                "Start driving when this banner disappears. 60 seconds.".into());
            tracing::info!(variant=variant(), "BLACK-TEA drive test armed");
        }
    }

    fn finish(&self, duration: Duration) {
        let mut dt: Vec<_> = self.rows.iter().map(|r| r.dt).collect();
        dt.sort_unstable();
        let n=dt.len();
        let fps=n as f64 / duration.as_secs_f64();
        let tail=&dt[n-n.div_ceil(100)..];
        let low=1e6*tail.len() as f64 / tail.iter().map(|v|u64::from(*v)).sum::<u64>().max(1) as f64;
        let p99=dt[(n*99).div_ceil(100)-1] as f64 / 1000.0;
        let peak=self.rows.iter().map(|r| r.used).max().unwrap_or_default() >> 20;
        let slow=dt.iter().filter(|&&d| d>=50000).count();
        let written=self.write_file();
        tracing::info!(variant=variant(),frames=n, seconds=duration.as_secs_f64(), fps, low, p99, peak, slow, file=?written, "BLACK-TEA drive test complete");
        let text=if written.is_ok() {"Drive complete"} else {"Drive complete - CSV error"};
        banner(format!("{text}   /   {fps:.1} FPS   /   1% low {low:.1}"),
            format!("p99 {p99:.1} ms   /   {slow} frames >= 50 ms   /   {peak} MiB"));
    }

    fn write_file(&self) -> std::io::Result<std::path::PathBuf> {
        let mut dir=std::env::current_exe()?;
        dir.pop(); dir.push("DriveResults");
        std::fs::create_dir_all(&dir)?;
        let at=std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap_or_default().as_millis();
        let path=dir.join(format!("drive-{}-{}-{}.csv",at,std::process::id(),variant()));
        let mut out=std::io::BufWriter::new(std::fs::File::create_new(&path)?);
        writeln!(out,"dt_us,draws,vram_bytes,target_bytes,budget_bytes,pressure,generated_each,rr_requested,dropped,indirect,rr_used,fallback,making,transition,translate_us,sleep_us,early_us,uploads_us,pso_us,gpu_wait_us,present_us,lists_us,reflex_us,compute_batches,upload_marks,compute_waits")?;
        for s in &self.rows {
            write!(out,"{},{},{},{},{},{},{},{}",s.dt,s.draws,s.used,s.target,s.budget,s.pressure,s.fg,u8::from(s.rr))?;
            for value in s.totals { write!(out,",{}",value)?; }
            write!(out,",{},{}",s.making,u8::from(s.edited))?;
            for value in s.timing { write!(out,",{}",value)?; }
            for value in s.queue_delta { write!(out,",{}",value)?; }
            writeln!(out)?;
        }
        out.flush()?;
        Ok(path)
    }
}
