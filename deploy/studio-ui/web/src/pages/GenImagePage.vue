<script setup lang="ts">
import { ChevronDown, ImageIcon, Loader2, Sparkles } from '@lucide/vue'
import { onBeforeUnmount, onMounted, ref } from 'vue'
import GenJobCard from '@/components/GenJobCard.vue'
import ImageSlot from '@/components/ImageSlot.vue'
import Segmented from '@/components/Segmented.vue'
import { Button } from '@/components/ui/button'
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/components/ui/collapsible'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import { gen, refreshJobs, startImage, stopPolling } from '@/gen'
import { IMAGE_DEFAULTS, IMAGE_SIZES, QWEN_NAMES, QWEN_SAKURA } from '@/lib/presets'

const advanced = ref(false)
const num = (v: string | number, fallback: number, min: number, max: number) => {
  const n = Number(v)
  return Number.isFinite(n) && `${v}` !== '' ? Math.min(max, Math.max(min, n)) : fallback
}
onMounted(() => refreshJobs('image'))
onBeforeUnmount(() => stopPolling('image'))

function onKey(e: KeyboardEvent) {
  if (e.key === 'Enter' && (e.ctrlKey || e.metaKey))
    startImage()
}
</script>

<template>
  <div class="mx-auto flex max-w-5xl flex-col gap-5 px-4 py-6">
    <section class="space-y-4 rounded-xl border border-foreground/5 bg-card/60 p-4">
      <h2 class="flex items-center gap-2 text-lg font-semibold">
        <ImageIcon class="size-5 text-primary" /> 生圖（T2I）
      </h2>
      <div class="flex flex-col gap-4 md:flex-row">
        <div class="flex-1 space-y-1.5">
          <Label for="img-prompt">提示詞（英文效果最好；可以在「提示詞聊天」請 Gemma 寫）</Label>
          <Textarea id="img-prompt" v-model="gen.image.prompt" class="min-h-28" placeholder="A young woman with short black hair in a yellow raincoat, standing under a convenience store awning at night, neon reflections on the wet street, medium shot, 50mm, photorealistic." data-testid="img-prompt" @keydown="onKey" />
        </div>
        <ImageSlot v-model="gen.image.reference" label="參考圖（選填）" hint="同一個人：臉、髮型、衣服會照著畫" testid="img-reference" />
      </div>
      <div class="flex flex-wrap items-center gap-3">
        <span class="w-10 text-sm text-muted-foreground">尺寸</span>
        <Segmented v-model="gen.image.size" :options="IMAGE_SIZES" testid="img-size" />
      </div>
      <div class="flex flex-wrap items-center gap-3">
        <span class="w-10 text-sm text-muted-foreground">張數</span>
        <Segmented :model-value="`${gen.image.count}`" :options="[1, 2, 4, 8].map(n => ({ id: `${n}`, label: `${n} 張` }))" testid="img-count" @update:model-value="v => gen.image.count = Number(v)" />
      </div>
      <Collapsible v-model:open="advanced">
        <CollapsibleTrigger as-child>
          <Button variant="link" size="sm" class="h-6 px-0 text-muted-foreground">
            進階 <ChevronDown class="transition-transform" :class="advanced ? 'rotate-180' : ''" />
          </Button>
        </CollapsibleTrigger>
        <CollapsibleContent class="space-y-3 pt-2">
          <div class="flex flex-wrap gap-4">
            <div class="space-y-1">
              <Label for="img-seed">Seed（-1 = 隨機）</Label>
              <Input id="img-seed" :model-value="gen.image.seed" type="number" class="w-32" @update:model-value="v => gen.image.seed = num(v, -1, -1, 2 ** 31)" />
            </div>
            <div class="space-y-1">
              <Label for="img-steps">步數</Label>
              <Input id="img-steps" :model-value="gen.image.steps" type="number" class="w-24" @update:model-value="v => gen.image.steps = num(v, IMAGE_DEFAULTS.steps, 1, 50)" />
            </div>
            <div class="space-y-1">
              <Label for="img-cfg">CFG</Label>
              <Input id="img-cfg" :model-value="gen.image.cfgscale" type="number" step="0.1" class="w-24" @update:model-value="v => gen.image.cfgscale = num(v, IMAGE_DEFAULTS.cfgscale, 0, 20)" />
            </div>
          </div>
          <dl class="grid grid-cols-[5.5rem_1fr] gap-x-3 gap-y-1 rounded-lg border border-foreground/5 bg-background/40 p-3 text-xs" data-testid="img-combo">
            <dt class="text-muted-foreground">模型</dt><dd class="font-mono break-all">{{ IMAGE_DEFAULTS.model }}</dd>
            <dt class="text-muted-foreground">Qwen 編碼器</dt><dd class="font-mono break-all">{{ QWEN_NAMES[QWEN_SAKURA] }}<br>{{ QWEN_SAKURA }}</dd>
            <dt class="text-muted-foreground">取樣</dt><dd class="font-mono">{{ gen.image.steps }} 步、CFG {{ gen.image.cfgscale }}、{{ IMAGE_DEFAULTS.sampler }}／{{ IMAGE_DEFAULTS.scheduler }}</dd>
          </dl>
        </CollapsibleContent>
      </Collapsible>
      <div class="flex flex-wrap items-center gap-3">
        <Button size="lg" :disabled="gen.starting.image" data-testid="img-run" @click="startImage">
          <Loader2 v-if="gen.starting.image" class="animate-spin" /><Sparkles v-else /> 生成 {{ gen.image.count }} 張
        </Button>
        <span class="text-xs text-muted-foreground">Ctrl+Enter 也可以送出。約 40 秒一張；剛跑完影片的話要先切換模型，多 2～3 分鐘。</span>
      </div>
    </section>

    <section class="space-y-3" data-testid="img-jobs">
      <h3 class="text-sm font-medium text-muted-foreground">
        歷史（關掉頁面也會繼續跑）
      </h3>
      <p v-if="gen.loaded.image && !gen.jobs.image.length" class="text-sm text-muted-foreground">
        還沒有生成過圖片。
      </p>
      <GenJobCard v-for="j in gen.jobs.image" :key="j.ID" :job="j" />
    </section>
  </div>
</template>
