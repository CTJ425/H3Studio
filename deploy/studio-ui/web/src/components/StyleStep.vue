<script setup lang="ts">
import { ChevronDown } from '@lucide/vue'
import { computed, ref } from 'vue'
import Segmented from '@/components/Segmented.vue'
import StepCard from '@/components/StepCard.vue'
import { Button } from '@/components/ui/button'
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/components/ui/collapsible'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import PresetCombo from '@/components/PresetCombo.vue'
import { PRESETS, RESOLUTIONS } from '@/lib/presets'
import { studio, videoSize } from '@/studio'

const advanced = ref(false)
const presetOptions = PRESETS.map(p => ({ id: p.id, label: p.label, hint: p.title }))
const modeOptions = [
  { id: 'keyframe', label: '先畫關鍵影格再動起來' },
  { id: 'chain', label: '直接串接成影片' },
]
const mode = computed({ get: () => studio.mode as string, set: v => studio.mode = v as typeof studio.mode })
const size = computed(() => videoSize())
const num = (v: string | number, fallback: number) => Number.isFinite(Number(v)) && `${v}` !== '' ? Number(v) : fallback
</script>

<template>
  <StepCard :n="2" title="風格">
    <div class="flex flex-wrap items-center gap-3">
      <span class="w-10 text-sm text-muted-foreground">模型</span>
      <Segmented v-model="studio.preset" :options="presetOptions" testid="presets" />
    </div>
    <PresetCombo class="sm:ml-[3.25rem]" :preset-id="studio.preset" :width="size[0]" :height="size[1]" note="影片和關鍵影格都用這個" />
    <div class="flex flex-wrap items-center gap-3">
      <span class="w-10 text-sm text-muted-foreground">畫面</span>
      <Segmented v-model="studio.res" :options="RESOLUTIONS" testid="res" />
    </div>
    <div class="flex flex-wrap items-center gap-3">
      <span class="w-10 text-sm text-muted-foreground">做法</span>
      <Segmented v-model="mode" :options="modeOptions" testid="mode" />
    </div>
    <p class="text-sm text-muted-foreground">
      {{ studio.mode === 'keyframe'
        ? '先用 H3-Image 畫出每一鏡的頭尾畫面，你看過滿意再讓影片模型補中間的動作（FL2VA）。人物最穩定，壞了只影響一鏡。'
        : '不畫影格，每一鏡從上一鏡的最後一格繼續。比較快開始，但越後面越容易走樣。' }}
    </p>

    <Collapsible v-model:open="advanced">
      <CollapsibleTrigger as-child>
        <Button variant="link" size="sm" class="h-6 px-0 text-muted-foreground">
          <ChevronDown class="transition-transform" :class="advanced && 'rotate-180'" /> 進階
        </Button>
      </CollapsibleTrigger>
      <CollapsibleContent class="mt-3 grid gap-4 sm:grid-cols-3">
        <div class="grid gap-1.5">
          <Label>寫分鏡用的模型</Label>
          <Select v-model="studio.llm">
            <SelectTrigger class="w-full">
              <SelectValue placeholder="預設模型" />
            </SelectTrigger>
            <SelectContent>
              <SelectItem v-for="m in studio.llmModels" :key="m" :value="m">
                {{ m }}
              </SelectItem>
            </SelectContent>
          </Select>
        </div>
        <div class="grid gap-1.5">
          <Label>種子（-1 = 隨機）</Label>
          <Input :model-value="studio.seed" type="number" @update:model-value="v => studio.seed = num(v, -1)" />
        </div>
        <div class="grid gap-1.5">
          <Label>每鏡最短／最長秒數</Label>
          <div class="flex items-center gap-2">
            <Input :model-value="studio.shotMin" type="number" min="4" max="10" @update:model-value="v => studio.shotMin = num(v, 4)" />
            <span class="text-muted-foreground">～</span>
            <Input :model-value="studio.shotMax" type="number" min="4" max="10" @update:model-value="v => studio.shotMax = num(v, 8)" />
          </div>
        </div>
      </CollapsibleContent>
    </Collapsible>
  </StepCard>
</template>
