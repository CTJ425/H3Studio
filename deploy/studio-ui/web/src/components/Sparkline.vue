<script setup lang="ts">
import { computed, ref } from 'vue'

/** Bars over the last minute and a half, one series: thin bars, 2px gaps, rounded tops on the baseline. Hover shows the value at that second. */
const props = defineProps<{ values: number[], times: number[], max: number, unit: string, digits?: number }>()
const hover = ref<number | null>(null)
const W = 240
const H = 36
const bars = computed(() => {
  const n = Math.max(props.values.length, 1)
  const slot = W / 90
  const offset = (90 - n) * slot
  return props.values.map((v, i) => {
    const h = props.max > 0 ? Math.max(v > 0 ? 1.5 : 0, Math.min(1, v / props.max) * H) : 0
    return { x: offset + i * slot, w: Math.max(0.8, slot - 1), h, v }
  })
})
const readout = computed(() => {
  if (hover.value === null)
    return null
  const v = props.values[hover.value]
  const t = props.times[hover.value]
  if (v === undefined || t === undefined)
    return null
  return `${new Date(t).toLocaleTimeString('zh-TW', { hour12: false })}  ${v.toFixed(props.digits ?? 0)} ${props.unit}`
})
function move(e: MouseEvent) {
  const box = (e.currentTarget as SVGElement).getBoundingClientRect()
  const x = (e.clientX - box.left) / box.width * W
  let best: number | null = null
  bars.value.forEach((b, i) => {
    if (x >= b.x - 1 && x <= b.x + b.w + 1)
      best = i
  })
  hover.value = best
}
</script>

<template>
  <div class="relative">
    <svg :viewBox="`0 0 ${W} ${H}`" preserveAspectRatio="none" class="h-9 w-full" role="img" :aria-label="`最近 90 秒，單位 ${unit}`" @mousemove="move" @mouseleave="hover = null">
      <rect v-for="(b, i) in bars" :key="i" :x="b.x" :y="H - b.h" :width="b.w" :height="b.h" rx="1"
            :class="hover === i ? 'fill-foreground' : 'fill-primary/80'" />
    </svg>
    <span v-if="readout" class="pointer-events-none absolute -top-6 right-0 rounded bg-popover px-1.5 py-0.5 font-mono text-[11px] text-popover-foreground ring-1 ring-foreground/10">{{ readout }}</span>
  </div>
</template>
