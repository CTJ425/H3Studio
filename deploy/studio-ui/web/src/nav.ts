import { ref } from 'vue'

export const VIEWS = ['studio', 'image', 'video', 'ref', 'chat', 'monitor'] as const
export type View = typeof VIEWS[number]

function fromHash(): View {
  const h = location.hash.slice(1)
  return (VIEWS as readonly string[]).includes(h) ? h as View : 'studio'
}

/** Which page is shown; kept in the URL hash (#image, #video, #chat, #monitor) so a reload or bookmark opens the same page. */
export const view = ref<View>(fromHash())

export function go(v: View): void {
  view.value = v
  history.replaceState(null, '', v === 'studio' ? location.pathname + location.search : `#${v}`)
  window.scrollTo({ top: 0 })
}

window.addEventListener('hashchange', () => (view.value = fromHash()))
