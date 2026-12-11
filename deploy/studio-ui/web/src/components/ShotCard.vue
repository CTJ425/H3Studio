<script setup lang="ts">
import type { Shot } from '@/api/types'
import type { ZhField } from '@/studio'
import { ArrowLeftRight, ChevronDown, Languages, Loader2, Sparkles, Trash2 } from '@lucide/vue'
import { computed, ref, watch } from 'vue'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/components/ui/collapsible'
import { Input } from '@/components/ui/input'
import { Textarea } from '@/components/ui/textarea'
import { englishField, fillChinese, PAIRS, removeShot, rewriteShot, studio, syncPair } from '@/studio'

const props = defineProps<{ shot: Shot, index: number }>()
const busy = ref(false)
const open = ref(false)

const syncing = (zh: ZhField) => studio.syncing.includes(`${props.index}:${zh}`)
const anySyncing = computed(() => PAIRS.some(p => syncing(p.zh)))
const missingChinese = computed(() => PAIRS.some(p => `${props.shot[englishField(props.shot, p.zh)] ?? ''}`.trim() && !`${props.shot[p.zh] ?? ''}`.trim()))

/** Text bound to one side of a pair (English key depends on the shot: 'prompt' for imported shots). */
function model(zh: ZhField, side: 'en' | 'zh') {
  const key = side === 'zh' ? zh : englishField(props.shot, zh)
  return computed({
    get: () => `${props.shot[key] ?? ''}`,
    set: (v: string) => { props.shot[key] = v },
  })
}
const fields = PAIRS.map(p => ({ ...p, en: model(p.zh, 'en'), zhText: model(p.zh, 'zh') }))

// Older or imported storyboards have no Chinese yet: fill it when the details are first opened.
watch(open, (v) => {
  if (v && missingChinese.value)
    fillChinese(props.index)
})

async function rewrite() {
  busy.value = true
  await rewriteShot(props.index)
  busy.value = false
}
</script>

<template>
  <div class="rounded-lg border border-foreground/5 bg-background/40 p-3" data-testid="shot">
    <div class="flex flex-wrap items-center gap-2">
      <span class="w-14 shrink-0 text-sm font-medium text-muted-foreground">第 {{ index + 1 }} 鏡</span>
      <Input v-model="shot.scene_zh" placeholder="這一鏡的中文摘要" class="min-w-48 flex-1" />
      <Input
        :model-value="shot.seconds" type="number" min="4" max="10" class="w-16" title="秒數"
        @update:model-value="v => shot.seconds = Number(v) || 6"
      />
      <span class="text-sm text-muted-foreground">秒</span>
      <Button variant="ghost" size="sm" :disabled="busy || anySyncing" title="請 Gemma 重寫這一鏡" @click="rewrite">
        <Loader2 v-if="busy" class="animate-spin" /><Sparkles v-else /> AI 重寫
      </Button>
      <Button variant="ghost" size="icon-sm" title="刪除這一鏡" @click="removeShot(index)">
        <Trash2 />
      </Button>
    </div>
    <Collapsible v-model:open="open">
      <CollapsibleTrigger as-child>
        <Button variant="link" size="sm" class="mt-1 h-6 px-0 text-muted-foreground" data-testid="shot-details">
          <ChevronDown class="transition-transform" :class="open && 'rotate-180'" /> 中英對照細節
          <Badge v-if="anySyncing" variant="secondary" class="ml-1">
            <Loader2 class="animate-spin" /> 同步中
          </Badge>
        </Button>
      </CollapsibleTrigger>
      <CollapsibleContent class="mt-2 flex flex-col gap-3">
        <p class="flex items-center gap-1.5 text-xs text-muted-foreground">
          <ArrowLeftRight class="size-3.5" /> 改完任一邊、游標離開欄位後，Gemma 會自動改寫另一邊。影片只讀英文。
        </p>
        <div v-for="f in fields" :key="f.zh" class="grid gap-1.5">
          <span class="flex items-center gap-2 text-sm font-medium">
            {{ f.label }}
            <Loader2 v-if="syncing(f.zh)" class="size-3.5 animate-spin text-primary" />
          </span>
          <div class="grid gap-2 md:grid-cols-2">
            <div class="relative">
              <span class="absolute top-1.5 right-2 text-[10px] text-muted-foreground">中文</span>
              <Textarea
                v-model="f.zhText.value" :rows="f.rows" :disabled="syncing(f.zh)" class="pr-10"
                :data-testid="`zh-${f.zh}`" @change="syncPair(index, f.zh, 'zh')"
              />
            </div>
            <div class="relative">
              <span class="absolute top-1.5 right-2 text-[10px] text-muted-foreground">EN</span>
              <Textarea
                v-model="f.en.value" :rows="f.rows" :disabled="syncing(f.zh)" class="pr-10"
                :data-testid="`en-${f.zh}`" @change="syncPair(index, f.zh, 'en')"
              />
            </div>
          </div>
        </div>
        <Button v-if="missingChinese" variant="outline" size="sm" class="w-fit" :disabled="anySyncing" @click="fillChinese(index)">
          <Languages /> 補上中文
        </Button>
      </CollapsibleContent>
    </Collapsible>
  </div>
</template>
