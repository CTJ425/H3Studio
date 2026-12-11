/** Shapes returned by the H3Studio SwarmUI extension (C#: StoryboardPlanner, KeyframeGenerator, StoryboardRunner). */

export interface Shot {
  seconds: number
  chain?: boolean
  scene_zh?: string
  /** English action written by the planner (used in the video prompt). */
  action?: string
  /** Plain prompt of imported shots (used instead of action). */
  prompt?: string
  camera?: string
  end_frame?: string
  /** Traditional Chinese twins of action / camera / end_frame: what the user reads; the video model only gets the English. */
  action_zh?: string
  camera_zh?: string
  end_frame_zh?: string
  [key: string]: unknown
}

export interface Storyboard {
  title: string
  topic: string
  outline: string
  character: string
  style: string
  audio: string
  start_frame: string
  /** Character reference: data URL (upload) or View/ URL (generated). */
  reference: string | null
  /** shots + 1 entries: keyframe i is the start of shot i, null = not drawn yet. */
  keyframes: (string | null)[]
  shots: Shot[]
  [key: string]: unknown
}

export type JobState = 'queued' | 'running' | 'done' | 'failed' | 'cancelled' | 'interrupted'

export interface Plan {
  ID: string
  State: JobState
  Step: number
  Steps: number
  Log: string[]
  Error?: string
  Storyboard?: Storyboard
  SavedAs?: string
  /** ISO time with the server's UTC offset. */
  Created: string
}

export interface KeyframeJob {
  ID: string
  State: JobState
  Todo: number[]
  Frames: (string | null)[]
  Reference?: string | null
  Current: number
  Log: string[]
  Error?: string
}

export interface VideoJob {
  ID: string
  Title: string
  State: JobState
  /** Composed prompts: only the count is used by the UI. */
  Shots: string[]
  Frames: number[]
  Current: number
  Clips: string[]
  Final?: string | null
  Error?: string | null
  Log: string[]
  Created: string
  UsesKeyframes: boolean
}

export interface JobSummary {
  id: string
  title: string
  state: JobState
  current: number
  total: number
  done: number
  final?: string | null
  error?: string | null
  last_log?: string
}

export interface SavedStoryboard {
  name: string
  modified: string
}

/** A single generation (生圖 / 生影片 pages). */
export interface GenJob {
  ID: string
  Kind: 'image' | 'video'
  Engine: string
  Title: string
  Prompt: string
  State: 'queued' | 'running' | 'done' | 'failed' | 'cancelled' | 'interrupted'
  Count: number
  Seconds: number
  Params: Record<string, unknown>
  HasImage: boolean
  HasEndImage: boolean
  Outputs: string[]
  Durations: number[]
  Error: string | null
  Log?: string[]
  Created: string
  Started: string | null
  Finished: string | null
  /** 0 = running now, N = N jobs ahead, -1 = not queued. */
  Position: number
  /** While running: live progress from SwarmUI (percent of the whole job and of the current step, 0..1). */
  Live?: { percent: number, part: number, parts: number, step: number, phase?: ComfyPhase | null }
  /** Ref2VA jobs: the mode and what was given. */
  /** Fun ControlNet steering: the control type and strength. */
  Control?: { type: 'canny' | 'pose' | 'inpaint' | 'inpaint_canny', strength: number, box?: string } | null
  Ref?: { mode: string, pictures: number, has_video: boolean, has_audio: boolean, keep_sound: boolean, join: boolean } | null
}

/** Gemma's look at a video or picture (H3StudioRefDescribe). */
export interface RefDescription {
  people: { where: string, looks: string }[]
  scene: string
  action: string
  camera: string
  sound: string
  people_zh: string
  scene_zh: string
  action_zh: string
}

export interface Engine {
  ID: string
  Kind: 'image' | 'video'
  Label: string
  Defaults: Record<string, unknown>
  TakesImage: boolean
  TakesEndImage: boolean
}

export interface StatSample {
  T: number
  Cpu: number
  Gpu: number
  VramGB: number
  PowerW: number
  TokensPerSecond: number
  DiskReadMBs: number
  DiskWriteMBs: number
}

export interface SystemStats {
  now: {
    time: string
    cpu?: { load: number, model: string, cores: number, threads: number }
    ram?: { used_gb: number, total_gb: number }
    disk?: { read_mbs: number, write_mbs: number }
    gpu?: { name: string, load: number, vram_used_gb: number, vram_total_gb: number, freq_mhz: number, freq_max_mhz: number, temp_pkg?: number, temp_vram?: number, power_w?: number, power_cap_w?: number, fan_rpm?: number } | null
    llm?: { state: 'offline' | 'unloaded' | 'loading' | 'idle' | 'reading' | 'generating', model?: string, error?: string, ctx_total?: number, ctx_used?: number, tokens_per_second?: number, prompt_tokens?: number, prompt_processed?: number, output_tokens?: number, max_tokens?: number }
  }
  history: StatSample[]
  llm_requests: { Time: string, PromptTokens: number, OutputTokens: number, Seconds: number, TokensPerSecond: number }[]
  /** The running job first (started set), then the waiting ones. percent: the whole job 0..1, from SwarmUI's live progress;
   *  part/parts: which image, frame or shot is being made (0-based); step: how far the current workflow node is, 0..1. */
  queue: { kind: string, id: string, title: string, queued: string, started: string | null, percent: number, part: number, parts: number, step: number }[]
  recent: { kind: string, id: string, title: string, state: string, progress: string, created: string, seconds?: string | null }[]
  /** What ComfyUI is doing now (null when idle): phase id, a Chinese label, the node class, sampler step n of steps, seconds in this phase. */
  comfy?: ComfyPhase | null
}

export interface ComfyPhase {
  phase: 'restart' | 'prepare' | 'load' | 'encode' | 'input' | 'sample_load' | 'sample' | 'decode' | 'upscale' | 'save' | 'finishing' | 'node'
  label: string
  node?: string | null
  step: number
  steps: number
  seconds: number
}
