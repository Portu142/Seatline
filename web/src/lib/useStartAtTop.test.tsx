// @vitest-environment jsdom
import { act, useEffect } from 'react'
import { createRoot } from 'react-dom/client'
import { MemoryRouter, type NavigateFunction, useNavigate } from 'react-router'
import { expect, test, vi } from 'vitest'
import { useStartAtTop } from './useStartAtTop'

let go: NavigateFunction
function Page() {
  useStartAtTop()
  const navigate = useNavigate()
  useEffect(() => {
    go = navigate
  })
  return null
}

test('another page starts at its top, but going back or a change in the same page does not move it', async () => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true)
  const scrollTo = vi.spyOn(window, 'scrollTo').mockImplementation(() => {})
  const root = createRoot(document.createElement('div'))
  await act(async () =>
    root.render(
      <MemoryRouter>
        <Page />
      </MemoryRouter>,
    ),
  )
  expect(scrollTo).not.toHaveBeenCalled()
  await act(async () => go('/screenings/1'))
  expect(scrollTo).toHaveBeenCalledExactlyOnceWith(0, 0)
  await act(async () => go('/screenings/1?day=2'))
  await act(async () => go(-2))
  expect(scrollTo).toHaveBeenCalledTimes(1)
  await act(async () => root.unmount())
  vi.unstubAllGlobals()
})
