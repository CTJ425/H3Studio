<script setup lang="ts">
import { ImagePlus, RefreshCw, Sparkles, Square, X } from '@lucide/vue'
import { computed, ref } from 'vue'
import StatusText from '@/components/StatusText.vue'
import StepCard from '@/components/StepCard.vue'
import { Button } from '@/components/ui/button'
import { cancelKeyframes, startKeyframes, studio, videoSize } from '@/studio'

const fileInput = ref<HTMLInputElement>()
const keyframe = computed(() => studio.mode === 'keyframe')
const portrait = computed(() => {
  const [w, h] = videoSize()
  return h > w
})
const drawn = computed(() => studio.board.keyframes.filter(Boolean).length)
const idleText = computed(() => studio.board.shots.length
  ? `影格 ${drawn.value}/${studio.board.keyframes.length}${studio.board.reference ? '' : '（建議先準備參考圖）'}`
  : '先完成步驟 1 的分鏡。')

/** Photos are scaled to at most 1024 px in the browser: H3-Image uses less, and it keeps saved storyboards small. */
function upload(event: Event) {
  const file = (event.target as HTMLInputElement).files?.[0]
  ;(event.target as HTMLInputElement).value = ''
  if (!file)
    return
  const reader = new FileReader()
  reader.onload = () => {
    const img = new Image()
    img.onload = () => {
      const scale = Math.min(1, 1024 / Math.max(img.width, img.height))
      const canvas = document.createElement('canvas')
      canvas.width = Math.round(img.width * scale)
      canvas.height = Math.round(img.height * scale)
      canvas.getContext('2d')!.drawImage(img, 0, 0, canvas.width, canvas.height)
      studio.board.reference = canvas.toDataURL('image/jpeg', 0.92)
    }
    img.src = reader.result as string
  }
  reader.readAsDataURL(file)
}

function makeReference() {
  if (studio.board.reference && !confirm('取代目前的參考圖？'))
    return
  studio.board.reference = null
  startKeyframes(null, true)
}

function redrawAll() {
  if (confirm('全部影格重畫？已畫好的會被取代。'))
    startKeyframes(studio.board.keyframes.map((_, i) => i))
}
</script>

<template>
  <StepCard :n="3" :title="keyframe ? '角色與關鍵影格' : '起始畫面（選填）'">
    <div class="flex items-start gap-4">
      <div class="flex h-36 w-28 shrink-0 items-center justify-center overflow-hidden rounded-lg border border-dashed border-foreground/10 bg-background/60 text-xs text-muted-foreground" data-testid="reference">
        <img v-if="studio.board.reference" :src="studio.board.reference" alt="參考圖" class="size-full object-cover">
        <span v-else>沒有參考圖</span>
      </div>
      <div class="flex flex-col gap-3">
        <p class="text-sm text-muted-foreground">
          {{ keyframe
            ? '角色參考圖：每張關鍵影格都會照著它畫，可上傳你自己的照片。'
            : '上傳的照片會直接當作第 1 鏡的第一格（最像本人），之後每鏡從上一鏡的最後一格接下去。' }}
        </p>
        <div class="flex flex-wrap gap-2">
          <Button variant="outline" size="sm" :disabled="!!studio.kfJob" data-testid="ref-upload" @click="fileInput?.click()">
            <ImagePlus /> 上傳照片
          </Button>
          <Button v-if="keyframe" variant="outline" size="sm" :disabled="!!studio.kfJob" data-testid="ref-make" @click="makeReference">
            <Sparkles /> 用角色描述生成
          </Button>
          <Button v-if="studio.board.reference" variant="ghost" size="sm" :disabled="!!studio.kfJob" @click="studio.board.reference = null">
            <X /> 清除
          </Button>
          <input ref="fileInput" type="file" accept="image/*" class="hidden" @change="upload">
        </div>
      </div>
    </div>

    <template v-if="keyframe">
      <div class="flex flex-wrap items-center gap-3">
        <Button data-testid="kf-missing" :disabled="!!studio.kfJob || !studio.board.shots.length" @click="startKeyframes(null)">
          畫缺少的影格
        </Button>
        <Button variant="outline" :disabled="!!studio.kfJob || !studio.board.shots.length" @click="redrawAll">
          <RefreshCw /> 全部重畫
        </Button>
        <Button v-if="studio.kfJob" variant="outline" @click="cancelKeyframes">
          <Square /> 停止
        </Button>
        <StatusText :status="studio.kfJob || studio.kfStatus.text ? studio.kfStatus : { text: idleText, error: false }" testid="kf-status" />
      </div>
      <div v-if="studio.board.shots.length" class="grid gap-3" :class="portrait ? 'grid-cols-[repeat(auto-fill,minmax(110px,1fr))]' : 'grid-cols-[repeat(auto-fill,minmax(160px,1fr))]'">
        <div v-for="(url, i) in studio.board.keyframes" :key="i" class="flex flex-col gap-1.5" data-testid="frame">
          <a v-if="url" :href="url" target="_blank" class="block overflow-hidden rounded-md border border-foreground/5" :class="portrait ? 'aspect-[9/16]' : 'aspect-video'">
            <img :src="url" :alt="`影格 ${i}`" class="size-full object-cover transition-transform hover:scale-105">
          </a>
          <div v-else class="flex items-center justify-center rounded-md border border-dashed border-foreground/10 bg-background/60 text-xs text-muted-foreground" :class="[portrait ? 'aspect-[9/16]' : 'aspect-video', studio.kfBusy.includes(i) && 'animate-pulse']">
            {{ studio.kfBusy.includes(i) ? '繪製中…' : '尚未畫' }}
          </div>
          <div class="flex items-center justify-between text-xs text-muted-foreground">
            <span>{{ i === 0 ? '開場' : `第 ${i} 鏡結尾` }}</span>
            <Button variant="ghost" size="xs" :disabled="!!studio.kfJob" @click="startKeyframes([i])">
              {{ url ? '重畫' : '畫' }}
            </Button>
          </div>
        </div>
      </div>
    </template>
  </StepCard>
</template>
