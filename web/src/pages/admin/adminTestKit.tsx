import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, type ReactElement } from 'react'
import { createRoot, type Root } from 'react-dom/client'

declare global {
  var IS_REACT_ACT_ENVIRONMENT: boolean
}
globalThis.IS_REACT_ACT_ENVIRONMENT = true

/** A tiny render harness for the admin pages and forms (no testing-library in this project). */
export function mountAdmin() {
  const container = document.createElement('div')
  document.body.append(container)
  const root: Root = createRoot(container)
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } })

  return {
    container,
    client,
    render(element: ReactElement) {
      act(() => root.render(<QueryClientProvider client={client}>{element}</QueryClientProvider>))
    },
    unmount() {
      act(() => root.unmount())
      container.remove()
    },
  }
}

/**
 * Waits for a check to pass, always inside `act`, so that what a request updates on arrival is part of the test. With
 * `vi.waitFor` it lands between two tries and React warns.
 */
export async function until(check: () => void) {
  const deadline = Date.now() + 2000
  for (;;) {
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 5))
    })
    try {
      return check()
    } catch (error) {
      if (Date.now() > deadline) throw error
    }
  }
}

/** The control a label points at. */
export function field(container: HTMLElement, label: string): HTMLInputElement | HTMLSelectElement {
  const match = [...container.querySelectorAll('label')].find((l) => l.textContent === label)
  if (!match) throw new Error(`No label "${label}"`)
  const control = container.querySelector<HTMLInputElement | HTMLSelectElement>(`[id="${match.htmlFor}"]`)
  if (!control) throw new Error(`No control for "${label}"`)
  return control
}

export function button(container: HTMLElement, name: string): HTMLButtonElement {
  const match = [...container.querySelectorAll('button')].find(
    (b) => b.textContent === name || b.getAttribute('aria-label') === name,
  )
  if (!match) throw new Error(`No button "${name}"`)
  return match
}

/** Types into a control the way a person does, so React and react-hook-form see it. */
export function setValue(control: HTMLInputElement | HTMLSelectElement, value: string) {
  const proto = control instanceof HTMLSelectElement ? HTMLSelectElement.prototype : HTMLInputElement.prototype
  Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(control, value)
  act(() => {
    control.dispatchEvent(new Event(control instanceof HTMLSelectElement ? 'change' : 'input', { bubbles: true }))
  })
}

export async function click(control: HTMLElement) {
  await act(async () => {
    control.click()
  })
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 0))
  })
}
