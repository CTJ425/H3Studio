import { computed, ref, watch } from 'vue'

/** Light, dark, or follow the system ("auto"). Kept in localStorage; index.html applies it before the page draws. */
export type ThemeMode = 'light' | 'dark' | 'auto'
const KEY = 'h3studio.theme'
const media = window.matchMedia('(prefers-color-scheme: dark)')

function stored(): ThemeMode {
  const v = localStorage.getItem(KEY)
  return v === 'light' || v === 'dark' || v === 'auto' ? v : 'dark'
}

export const themeMode = ref<ThemeMode>(stored())
const systemDark = ref(media.matches)
media.addEventListener('change', e => (systemDark.value = e.matches))
/** The theme actually shown. */
export const resolvedTheme = computed<'light' | 'dark'>(() => themeMode.value === 'auto' ? (systemDark.value ? 'dark' : 'light') : themeMode.value)

/** llama.cpp's chat UI (same origin, in an iframe) keeps its theme in localStorage too: keep it in step, live and for its next load. */
export function applyThemeTo(doc: Document | null | undefined): void {
  if (!doc?.documentElement)
    return
  const dark = resolvedTheme.value === 'dark'
  doc.documentElement.classList.toggle('dark', dark)
  doc.documentElement.style.colorScheme = dark ? 'dark' : 'light'
}
export function syncChatSetting(): void {
  const mode = themeMode.value === 'auto' ? 'system' : themeMode.value
  localStorage.setItem('mode-watcher-mode', mode)
  try {
    const cfg = JSON.parse(localStorage.getItem('LlamaUi.config') ?? 'null')
    if (cfg && typeof cfg === 'object') {
      cfg.theme = mode
      localStorage.setItem('LlamaUi.config', JSON.stringify(cfg))
    }
  }
  catch {}
  for (const frame of document.querySelectorAll<HTMLIFrameElement>('iframe[src^="chat/"], iframe[src^="/chat/"]')) {
    try {
      applyThemeTo(frame.contentDocument)
    }
    catch {}
  }
}

/** Keeps a chat UI document on H3 Studio's theme: on its first visit it applies the server default (dark), so correct it whenever it drifts. */
export function followTheme(doc: Document | null | undefined): MutationObserver | null {
  if (!doc?.documentElement)
    return null
  const fix = () => {
    const want = resolvedTheme.value === 'dark'
    if (doc.documentElement.classList.contains('dark') !== want) {
      syncChatSetting()
      applyThemeTo(doc)
    }
  }
  const watcher = new MutationObserver(fix)
  watcher.observe(doc.documentElement, { attributes: true, attributeFilter: ['class'] })
  fix()
  return watcher
}

export function setTheme(mode: ThemeMode): void {
  themeMode.value = mode
}

watch(themeMode, (m) => {
  localStorage.setItem(KEY, m)
  syncChatSetting()
})
watch(resolvedTheme, () => {
  applyThemeTo(document)
  syncChatSetting()
}, { immediate: true })
