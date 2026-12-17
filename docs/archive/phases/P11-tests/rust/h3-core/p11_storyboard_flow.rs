//! P11 (TDD, red until implemented) — move to `crates/h3-core/tests/p11_storyboard_flow.rs`
//! when implementation starts (kept out of `crates/` so `tauri dev` does not rebuild while the
//! user is producing videos).
//!
//! Pure storyboard helpers for the simplified flow: preview stills, first-frame choice,
//! one-click production plan and stale flags. Spec: docs/phases/P11-storyboard-simplified.md.

use std::path::PathBuf;

use h3_core::storyboard::{
    ProducePlan, RenderTier, ShotSpec, ShotStatus, ShotTransition, StoryboardProject,
    StoryboardRenderConfig, apply_script_defaults, first_frame_for, mark_prompt_rewritten,
    needs_preview, plan_produce, preview_frames, preview_is_fresh, tier_size, video_satisfied,
};
use h3_core::{BackendKind, MIN_FRAMES};
use serde_json::{Value, json};

const FINAL: (u32, u32) = (640, 384);

fn shot_json(id: &str) -> Value {
    json!({
        "id": id,
        "index": 0,
        "scene_id": "sc_1",
        "title": id,
        "beat_summary": "小狗爬樹",
        "prompt": "A German Shepherd puppy climbs a tree.",
        "transition": "Cut",
        "frames": 121,
        "seed": 0,
        "status": "Draft",
        "locked": false
    })
}

fn shot(id: &str, patch: Value) -> ShotSpec {
    let mut v = shot_json(id);
    for (k, val) in patch.as_object().expect("patch object") {
        v[k] = val.clone();
    }
    serde_json::from_value(v).expect("valid shot json")
}

fn fresh() -> Value {
    json!({
        "preview_image_path": "C:/sb/previews/x.png",
        "preview_width": 640,
        "preview_height": 384,
        "preview_seed": 7
    })
}

fn merge(a: Value, b: Value) -> Value {
    let mut out = a;
    for (k, v) in b.as_object().unwrap() {
        out[k] = v.clone();
    }
    out
}

fn project(shots: Vec<ShotSpec>) -> StoryboardProject {
    let mut p: StoryboardProject = serde_json::from_value(json!({
        "id": "sb_p11",
        "title": "小狗爬樹",
        "premise": "小狗在爬樹，然後遇到小貓",
        "character_bible": "## 小狗\n垂耳",
        "target_shot_count": 4,
        "target_duration_sec": 20,
        "created_at_ms": 0,
        "updated_at_ms": 0
    }))
    .expect("valid project json");
    p.render_config = StoryboardRenderConfig::default();
    p.shots = shots;
    p
}

#[test]
fn projects_saved_before_p11_load_with_empty_preview_fields() {
    let s: ShotSpec = serde_json::from_value(shot_json("old")).unwrap();
    assert_eq!(s.preview_image_path, None);
    assert_eq!(s.preview_width, None);
    assert_eq!(s.preview_height, None);
    assert_eq!(s.preview_seed, 0);
    assert!(!s.preview_stale);
    assert!(!s.prompt_stale);
    let p = project(vec![s]);
    assert_eq!(p.script_premise, None);
    assert_eq!(p.script_bible, None);
}

#[test]
fn preview_frames_follow_the_same_ltx_rule_as_the_command_builder() {
    let mut cfg = StoryboardRenderConfig::default();
    cfg.backend = BackendKind::ComfyUi;
    cfg.diffusion_model = Some("ltx25_uncensored_v1.1-Q4_K_M.gguf".into());
    assert_eq!(preview_frames(&cfg), 9);
    cfg.diffusion_model = Some("LTX-2.5-distilled.gguf".into());
    assert_eq!(preview_frames(&cfg), 9);
    cfg.diffusion_model = Some("minimax_h3_fl2va_pruned-Q4_K.gguf".into());
    assert_eq!(preview_frames(&cfg), MIN_FRAMES);
    cfg.backend = BackendKind::Ncnn;
    cfg.diffusion_model = Some("ltx25.gguf".into());
    assert_eq!(preview_frames(&cfg), MIN_FRAMES);
}

#[test]
fn tier_size_uses_the_draft_or_final_resolution() {
    let mut cfg = StoryboardRenderConfig::default();
    cfg.active_tier = RenderTier::Final;
    assert_eq!(tier_size(&cfg), (cfg.width, cfg.height));
    cfg.active_tier = RenderTier::Draft;
    assert_eq!(tier_size(&cfg), (cfg.draft_width, cfg.draft_height));
}

#[test]
fn a_preview_is_fresh_only_when_present_not_stale_and_at_the_current_size() {
    assert!(preview_is_fresh(&shot("a", fresh()), FINAL));
    assert!(!preview_is_fresh(&shot("b", json!({})), FINAL));
    assert!(!preview_is_fresh(&shot("c", merge(fresh(), json!({"preview_stale": true}))), FINAL));
    assert!(!preview_is_fresh(&shot("d", fresh()), (512, 320)));
}

#[test]
fn first_frame_prefers_previous_last_frame_then_anchor_then_fresh_preview() {
    let shots = vec![
        shot("s0", merge(fresh(), json!({"last_frame_path": "C:/f/s0_last.png"}))),
        shot("s1", json!({"transition": "Continue"})),
        shot("s2", merge(fresh(), json!({"anchor_image_path": "C:/my/anchor.png"}))),
        shot("s3", fresh()),
        shot("s4", merge(fresh(), json!({"preview_stale": true}))),
        shot("s5", json!({})),
    ];
    assert_eq!(first_frame_for(&shots, 0, FINAL), Some(PathBuf::from("C:/sb/previews/x.png")));
    assert_eq!(first_frame_for(&shots, 1, FINAL), Some(PathBuf::from("C:/f/s0_last.png")));
    assert_eq!(first_frame_for(&shots, 2, FINAL), Some(PathBuf::from("C:/my/anchor.png")));
    assert_eq!(first_frame_for(&shots, 3, FINAL), Some(PathBuf::from("C:/sb/previews/x.png")));
    assert_eq!(first_frame_for(&shots, 3, (512, 320)), None, "preview at another size");
    assert_eq!(first_frame_for(&shots, 4, FINAL), None, "stale preview is not used");
    assert_eq!(first_frame_for(&shots, 5, FINAL), None, "pure T2V");
    // Continue as the very first shot has no previous frame.
    let lone = vec![shot("c0", json!({"transition": "Continue"}))];
    assert_eq!(first_frame_for(&lone, 0, FINAL), None);
}

/// Same cases as ui/src/lib/utils/shotEdit.test.ts `produceCases`.
fn produce_cases() -> Vec<ShotSpec> {
    vec![
        shot("missing_prompt", json!({"prompt": "  "})),
        shot("fresh", fresh()),
        shot("stale", merge(fresh(), json!({"preview_stale": true}))),
        shot(
            "done_locked",
            merge(
                fresh(),
                json!({"status": "Done", "locked": true, "rendered_tier": "Final", "video_path": "C:/out/a.mp4"}),
            ),
        ),
        shot("continue", json!({"transition": "Continue"})),
        shot("wrong_size", merge(fresh(), json!({"preview_width": 512, "preview_height": 320}))),
        shot("anchor", json!({"anchor_image_path": "C:/my/anchor.png"})),
        shot("locked_no_preview", json!({"locked": true})),
        shot(
            "draft_video",
            merge(fresh(), json!({"status": "Done", "rendered_tier": "Draft", "video_path": "C:/out/d.mp4"})),
        ),
    ]
}

#[test]
fn video_satisfied_requires_a_done_video_at_the_active_tier() {
    let s = produce_cases();
    assert!(video_satisfied(&s[3], RenderTier::Final));
    assert!(!video_satisfied(&s[8], RenderTier::Final), "Draft video while Final is active");
    assert!(video_satisfied(&s[8], RenderTier::Draft));
    assert!(!video_satisfied(&s[1], RenderTier::Final));
}

#[test]
fn needs_preview_ignores_the_lock_but_skips_continue_anchor_fresh_and_finished_shots() {
    let s = produce_cases();
    let want = [true, false, true, false, false, true, false, true, false];
    for (shot, expected) in s.iter().zip(want) {
        assert_eq!(needs_preview(shot, FINAL, RenderTier::Final), expected, "shot {}", shot.id);
    }
}

#[test]
fn plan_produce_lists_prompts_previews_and_renders_in_shot_order() {
    let p = project(produce_cases());
    assert_eq!(
        plan_produce(&p),
        ProducePlan {
            missing_prompts: vec![0],
            previews: vec![0, 2, 5, 7],
            renders: vec![0, 1, 2, 4, 5, 6, 7, 8],
        }
    );
}

#[test]
fn plan_produce_is_empty_when_everything_is_done() {
    let done = shot(
        "d",
        merge(fresh(), json!({"status": "Done", "rendered_tier": "Final", "video_path": "C:/o.mp4"})),
    );
    let plan = plan_produce(&project(vec![done]));
    assert!(plan.missing_prompts.is_empty() && plan.previews.is_empty() && plan.renders.is_empty());
}

#[test]
fn script_defaults_make_unlocked_shots_cut_and_clear_previews() {
    let mut shots = vec![
        shot("a", json!({})),
        shot("b", merge(fresh(), json!({"transition": "Continue", "preview_stale": true, "prompt_stale": true}))),
        shot("c", merge(fresh(), json!({"transition": "Continue", "locked": true}))),
    ];
    apply_script_defaults(&mut shots);
    assert_eq!(shots[1].transition, ShotTransition::Cut);
    assert_eq!(shots[1].preview_image_path, None);
    assert!(!shots[1].preview_stale && !shots[1].prompt_stale);
    // Locked shots are left exactly as they were.
    assert_eq!(shots[2].transition, ShotTransition::Continue);
    assert!(shots[2].preview_image_path.is_some());
}

#[test]
fn rewriting_a_prompt_clears_prompt_stale_and_invalidates_preview_and_video() {
    let mut shots = vec![
        shot(
            "a",
            merge(fresh(), json!({"prompt_stale": true, "status": "Done", "video_path": "C:/o.mp4", "rendered_tier": "Final"})),
        ),
        shot("b", json!({"prompt_stale": true})),
    ];
    mark_prompt_rewritten(&mut shots, 0);
    assert!(!shots[0].prompt_stale);
    assert!(shots[0].preview_stale);
    assert_eq!(shots[0].status, ShotStatus::Stale);

    mark_prompt_rewritten(&mut shots, 1);
    assert!(!shots[1].prompt_stale);
    assert!(!shots[1].preview_stale, "no preview to invalidate");
    assert_eq!(shots[1].status, ShotStatus::Draft);
}
