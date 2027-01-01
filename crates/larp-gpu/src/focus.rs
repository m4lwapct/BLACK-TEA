//! Independent work priorities. No changes to presentation or image settings.
use std::sync::OnceLock;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub(crate) enum Focus {
    Fps,
    Best,
    Balanced,
    Graphics,
}

pub(crate) fn current() -> Focus {
    static FOCUS: OnceLock<Focus> = OnceLock::new();
    *FOCUS.get_or_init(|| {
        let focus = match std::env::var("BLACK_TEA_FOCUS").as_deref() {
            Ok("FPS") => Focus::Fps,
            Ok("GIVE ME BEST" | "GIVE THE BEST") => Focus::Best,
            Ok("Graphics" | "ULTRA") => Focus::Graphics,
            _ => Focus::Balanced,
        };
        tracing::info!(?focus, "BLACK-TEA render priority");
        focus
    })
}
