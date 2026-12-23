type Listener = (event: PopStateEvent) => void

const listeners = new Set<Listener>()

// Chrome calls the listeners of the window in the order they were added, also the capturing ones, and lets React draw
// between one and the next. The router adds its own when it is first drawn, so this has to be loaded before that:
// main.tsx imports it. A test of something that imports it can run without a window.
if (typeof window !== 'undefined') {
  window.addEventListener('popstate', (event) => {
    for (const listener of [...listeners]) {
      // Set once a listener stops the event.
      if (event.cancelBubble) return
      listener(event)
    }
  })
}

/** Listens to the browser's back and forward before the router does, which `stopImmediatePropagation` hides them from. */
export function onPopStateFirst(listener: Listener): () => void {
  listeners.add(listener)
  return () => {
    listeners.delete(listener)
  }
}
