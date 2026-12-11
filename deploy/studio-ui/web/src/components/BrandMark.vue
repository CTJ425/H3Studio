<script setup lang="ts">
/** The H3 Studio mark: an H whose bar is a play button, over three film perforations (the 3). Same drawing as public/favicon.svg. */
const id = `h3g${Math.random().toString(36).slice(2, 8)}`
</script>

<template>
  <svg viewBox="0 0 64 64" role="img" aria-label="H3 Studio">
    <defs>
      <linearGradient :id="id" x1="0" y1="0" x2="1" y2="1">
        <stop offset="0" stop-color="#9B6BFF" />
        <stop offset="1" stop-color="#5B3BE0" />
      </linearGradient>
    </defs>
    <rect width="64" height="64" rx="15" :fill="`url(#${id})`" />
    <rect x="14" y="13" width="7.5" height="31" rx="3.75" fill="#fff" />
    <rect x="42.5" y="13" width="7.5" height="31" rx="3.75" fill="#fff" />
    <path d="M26.5 21.2 L38.6 28.5 L26.5 35.8 Z" fill="#fff" stroke="#fff" stroke-width="3" stroke-linejoin="round" />
    <rect x="20.5" y="49" width="5.5" height="5" rx="1.4" fill="#fff" fill-opacity=".85" />
    <rect x="29.25" y="49" width="5.5" height="5" rx="1.4" fill="#fff" fill-opacity=".85" />
    <rect x="38" y="49" width="5.5" height="5" rx="1.4" fill="#fff" fill-opacity=".85" />
  </svg>
</template>
