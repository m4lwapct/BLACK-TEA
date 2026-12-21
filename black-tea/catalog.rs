// Regenerate with rustc --edition 2024 catalog.rs && ./catalog.exe
#[allow(dead_code)]
#[path="../crates/larp-game/src/settings.rs"]
mod settings;

fn main() {
    use settings::When::*;
    let mut text = String::new();
    for s in settings::SETTINGS {
        let when = match s.when { Now => "Live", Reset => "Reset", Start(_) => "Restart" };
        let choices = s.choices.iter().map(|c| c.text).collect::<Vec<_>>().join("|");
        assert!(!s.about.contains(['\t','\n']));
        text += &format!("{}\t{:?}\t{}\t{}\t{}\t{}\n", s.key, s.page, when, s.label, choices, s.about);
    }
    std::fs::write("catalog.tsv", text).unwrap();
    let input = include_str!("../crates/larp-hle/src/modules/gameinput/mnk.rs");
    let keys = input.split_once("const DEFAULT_BINDINGS_INI: &str = \"\\").unwrap().1
        .split_once("\";").unwrap().0.trim_start().replace("\r\n","\n");
    std::fs::write("bindings.txt", keys).unwrap();
}
