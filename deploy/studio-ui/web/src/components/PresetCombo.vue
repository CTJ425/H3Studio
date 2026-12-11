<script setup lang="ts">
import { computed } from 'vue'
import { LORA_NAMES, PRESETS, QWEN_NAMES, VIDEO_BASE } from '@/lib/presets'

/** The exact combination behind a video preset, so it is clear what each button runs. */
const props = defineProps<{ presetId: string, width: number, height: number, note?: string }>()
const preset = computed(() => PRESETS.find(p => p.id === props.presetId))
const rows = computed(() => {
  const p = preset.value
  if (!p)
    return []
  const weights = p.params.loraweights.split(',')
  const loras = p.params.loras.split(',').map((name, i) => {
    const nice = Object.entries(LORA_NAMES).find(([k]) => name.startsWith(k))?.[1]
    return `${nice ?? name}（${name}）×${weights[i] ?? '1'}`
  })
  return [
    ['影片模型', p.params.model],
    ['LoRA', loras.join('\n')],
    ['Qwen 編碼器', `${QWEN_NAMES[p.params.qwenmodel] ?? p.params.qwenmodel}\n${p.params.qwenmodel}${props.note ? `\n${props.note}` : ''}`],
    ['VAE', VIDEO_BASE.vae],
    ['取樣', `${VIDEO_BASE.steps} 步、CFG ${VIDEO_BASE.cfgscale}、${VIDEO_BASE.sampler}／${VIDEO_BASE.scheduler}、${VIDEO_BASE.videofps} fps`],
    ['解析度', `${props.width}×${props.height}`],
  ] as [string, string][]
})
</script>

<template>
  <dl class="grid grid-cols-[5.5rem_1fr] gap-x-3 gap-y-1 rounded-lg border border-foreground/5 bg-background/40 p-3 text-xs" data-testid="preset-combo">
    <dt class="col-span-2 mb-1 text-sm font-medium">
      「{{ preset?.label }}」的組合：{{ preset?.title }}
    </dt>
    <template v-for="[k, v] in rows" :key="k">
      <dt class="text-muted-foreground">
        {{ k }}
      </dt>
      <dd class="font-mono break-all whitespace-pre-line">
        {{ v }}
      </dd>
    </template>
  </dl>
</template>
