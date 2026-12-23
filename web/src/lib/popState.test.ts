// @vitest-environment jsdom
import { afterEach, expect, test } from 'vitest'
import { onPopStateFirst } from './popState'

const stops: (() => void)[] = []
afterEach(() => stops.splice(0).forEach((stop) => stop()))

/** The router's listener, added when the app is first drawn: after this module and before the page that asks. */
function addRouterListener(heard: string[]) {
  const listener = () => heard.push('router')
  window.addEventListener('popstate', listener)
  stops.push(() => window.removeEventListener('popstate', listener))
}

test('a listener added after the router hears the event before it', () => {
  const heard: string[] = []
  addRouterListener(heard)
  stops.push(onPopStateFirst(() => heard.push('page')))
  window.dispatchEvent(new PopStateEvent('popstate'))
  expect(heard).toEqual(['page', 'router'])
})

test('it can hide the event from the router and from the other pages', () => {
  const heard: string[] = []
  addRouterListener(heard)
  stops.push(
    onPopStateFirst((event) => {
      heard.push('page')
      event.stopImmediatePropagation()
    }),
    onPopStateFirst(() => heard.push('other page')),
  )
  window.dispatchEvent(new PopStateEvent('popstate'))
  expect(heard).toEqual(['page'])
})

test('it is not called once it stops listening', () => {
  const heard: string[] = []
  onPopStateFirst(() => heard.push('page'))()
  window.dispatchEvent(new PopStateEvent('popstate'))
  expect(heard).toEqual([])
})
