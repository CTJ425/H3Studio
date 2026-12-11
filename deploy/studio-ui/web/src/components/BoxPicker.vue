<script setup lang="ts">
import { computed, ref } from 'vue'

/** Drag a box on a video frame. The frame is shown cropped to the output aspect (as the server crops it), so the box maps 1:1 to the output.
 *  The model value is "x,y,w,h" in fractions of the frame. */
const props = defineProps<{ src: string, width: number, height: number, testid?: string }>()
const model = defineModel<string>({ required: true })
const area = ref<HTMLDivElement | null>(null)
const start = ref<[number, number] | null>(null)

const box = computed(() => {
  const v = model.value.split(',').map(Number)
  return v.length === 4 && v.every(n => Number.isFinite(n)) ? v as [number, number, number, number] : [0.3, 0, 0.4, 1] as [number, number, number, number]
})

function point(e: PointerEvent): [number, number] {
  const r = area.value!.getBoundingClientRect()
  return [Math.min(1, Math.max(0, (e.clientX - r.left) / r.width)), Math.min(1, Math.max(0, (e.clientY - r.top) / r.height))]
}
const f = (n: number) => Math.round(n * 1000) / 1000

function down(e: PointerEvent) {
  (e.target as HTMLElement).setPointerCapture(e.pointerId)
  start.value = point(e)
}
function move(e: PointerEvent) {
  if (!start.value)
    return
  const [x0, y0] = start.value
  const [x1, y1] = point(e)
  const w = Math.abs(x1 - x0)
  const h = Math.abs(y1 - y0)
  if (w > 0.02 && h > 0.02)
    model.value = [f(Math.min(x0, x1)), f(Math.min(y0, y1)), f(w), f(h)].join(',')
}
function up() {
  start.value = null
}
</script>

<template>
  <div class="space-y-1" :data-testid="testid">
    <div
      ref="area" class="relative w-72 touch-none select-none overflow-hidden rounded-lg border border-foreground/15 bg-black"
      :style="{ aspectRatio: `${props.width} / ${props.height}` }"
      @pointerdown="down" @pointermove="move" @pointerup="up" @pointercancel="up"
    >
      <video :src="src" muted playsinline preload="auto" class="pointer-events-none size-full object-cover" data-testid="box-frame" @loadedmetadata="e => ((e.target as HTMLVideoElement).currentTime = 0.05)" />
      <div class="pointer-events-none absolute inset-0 bg-black/45" :style="{ clipPath: `polygon(0 0, 100% 0, 100% 100%, 0 100%, 0 0, ${box[0] * 100}% ${box[1] * 100}%, ${box[0] * 100}% ${(box[1] + box[3]) * 100}%, ${(box[0] + box[2]) * 100}% ${(box[1] + box[3]) * 100}%, ${(box[0] + box[2]) * 100}% ${box[1] * 100}%, ${box[0] * 100}% ${box[1] * 100}%)` }" />
      <div
        class="pointer-events-none absolute border-2 border-primary"
        :style="{ left: `${box[0] * 100}%`, top: `${box[1] * 100}%`, width: `${box[2] * 100}%`, height: `${box[3] * 100}%` }"
        data-testid="box-rect"
      />
    </div>
    <p class="text-xs text-muted-foreground">
      在畫面上拖出要重畫的範圍（框外保持原樣）
    </p>
  </div>
</template>
