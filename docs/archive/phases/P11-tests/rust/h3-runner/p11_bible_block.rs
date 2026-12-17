//! P11 (TDD, red until implemented) — move to `crates/h3-runner/tests/p11_bible_block.rs`
//! when implementation starts.
//!
//! The blueprint prompt used to squeeze the whole character bible into 50–80 English words;
//! with two characters the details (coat colour, "this is a cat") got lost and LTX drew the
//! kitten as a dog (P10 E2E). Structured Markdown (`##` per character) now asks Gemma for
//! one line per character. Spec: docs/phases/P11-storyboard-simplified.md.

use h3_runner::prompt_expander::blueprint_bible_block;

const STRUCTURED: &str = "## 小狗\n幼德國狼犬，黑棕毛色，垂耳\n## 小貓\n橘色虎斑小貓\n\n畫風：3D 動畫，暖色調";

#[test]
fn structured_bible_asks_for_one_line_per_named_character() {
    let block = blueprint_bible_block(STRUCTURED);
    assert!(block.contains(STRUCTURED), "the user's text is passed through verbatim");
    assert!(block.contains("小狗") && block.contains("小貓"));
    assert!(block.contains("one line per character"), "{block}");
    assert!(block.contains("25-45"), "per-character word budget: {block}");
    assert!(!block.contains("50-80"), "no single squeezed paragraph: {block}");
}

#[test]
fn plain_bible_keeps_the_previous_wording() {
    let block = blueprint_bible_block("幼德國狼犬，且垂耳");
    assert_eq!(
        block,
        "Translate, preserve, and lock this character & art style in concise English (50-80 words):\n幼德國狼犬，且垂耳"
    );
}

#[test]
fn empty_bible_keeps_the_previous_wording() {
    assert_eq!(
        blueprint_bible_block(""),
        "Create a concise English character_bible (50-80 words) locking the protagonist's exact face, fur/hair, age, outfit, art style, and lighting palette so every scene looks identical."
    );
}

#[test]
fn a_single_hash_heading_alone_is_not_treated_as_structured() {
    let block = blueprint_bible_block("# 角色\n幼德國狼犬");
    assert!(block.contains("50-80"), "{block}");
}
