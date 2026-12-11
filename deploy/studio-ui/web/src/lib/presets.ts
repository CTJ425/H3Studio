/** Video settings tested on the 12 GB Arc B580 (same combinations as the SwarmUI storyboard tab). LoRAs replace, never append. */
const TURBO = 'minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16'

/** Qwen text encoders that load on the B580 (SwarmUI "Qwen Model"). The ultra-heretic one is llama.cpp format and does not load. */
export const QWEN_SAKURA = 'Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M-14.05GiB.gguf'
export const QWEN_OFFICIAL = 'qwen3vl_32b_minimax_h3-Q4_K_M.gguf'
export const QWEN_NAMES: Record<string, string> = {
  [QWEN_SAKURA]: 'Sakura 未審查版（Qwen3-VL，含視覺）',
  [QWEN_OFFICIAL]: 'Qwen3-VL 32B 官方版',
}

export const VIDEO_BASE = {
  vae: 'minimax_h3_video_vae_fp16',
  steps: 4,
  cfgscale: 1,
  sampler: 'res_multistep',
  scheduler: 'simple',
  videofps: 24,
}

export interface Preset {
  id: string
  label: string
  title: string
  params: { model: string, loras: string, loraweights: string, qwenmodel: string }
}

export const PRESETS: Preset[] = [
  { id: 'normal', label: '一般', title: 'pruned Q4＋Turbo：預設，最穩', params: { model: 'minimax_h3_fl2va_pruned-Q4_K.gguf', loras: TURBO, loraweights: '1', qwenmodel: QWEN_SAKURA } },
  { id: 'uncensored', label: '未審查', title: 'Sulphur-3 Q4＋Turbo', params: { model: 'Sulphur-3-Q4_K_M.gguf', loras: TURBO, loraweights: '1', qwenmodel: QWEN_SAKURA } },
  { id: 'h3mystic', label: 'H3＋Mystic', title: 'pruned Q4＋Turbo＋MysticXXX V5（0.8）', params: { model: 'minimax_h3_fl2va_pruned-Q4_K.gguf', loras: `${TURBO},MysticXXX_MMH3-V5`, loraweights: '1,0.8', qwenmodel: QWEN_SAKURA } },
  { id: 'mystic', label: '未審查＋Mystic', title: 'Sulphur-3 Q4＋Turbo＋MysticXXX V5（0.8）', params: { model: 'Sulphur-3-Q4_K_M.gguf', loras: `${TURBO},MysticXXX_MMH3-V5`, loraweights: '1,0.8', qwenmodel: QWEN_SAKURA } },
]

export const RESOLUTIONS = [
  { id: '640x352', label: '橫 640×352', hint: '預設，最穩' },
  { id: '352x640', label: '直 352×640', hint: '手機直式、全身入鏡' },
  { id: '960x544', label: '精修 960×544', hint: '每鏡約 2.9 倍時間' },
] as const

export const LENGTHS = [
  { id: '12', label: '試跑 12 秒' },
  { id: '30', label: '短 30 秒' },
  { id: '60', label: '中 60 秒' },
  { id: 'custom', label: '自訂' },
] as const

export type Mode = 'keyframe' | 'chain'

/** H3-Image sizes for the 生圖 page (tested on the B580: about 38 s for 1280×704 once the model is loaded). */
export const IMAGE_SIZES = [
  { id: '1280x704', label: '橫 1280×704', hint: '16:9' },
  { id: '704x1280', label: '直 704×1280', hint: '9:16 手機' },
  { id: '1024x1024', label: '方 1024×1024', hint: '1:1' },
] as const

export const IMAGE_DEFAULTS = { model: 'minimax_h3_image_pruned-Q4_K_M.gguf', steps: 6, cfgscale: 1, sampler: 'euler', scheduler: 'simple' }

export const CLIP_SECONDS = [
  { id: '4', label: '4 秒' },
  { id: '6', label: '6 秒' },
  { id: '8', label: '8 秒' },
  { id: '10', label: '10 秒' },
  { id: 'custom', label: '自訂' },
] as const

/** Readable names for the LoRA files the presets use. */
export const LORA_NAMES: Record<string, string> = {
  'minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16': 'Turbo 4 步加速',
  'MysticXXX_MMH3': 'MysticXXX V5',
}
