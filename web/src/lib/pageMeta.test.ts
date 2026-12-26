// @vitest-environment jsdom
import { beforeEach, expect, test } from 'vitest'
import { t } from '../i18n'
import { applyMeta, metaFor } from './pageMeta'

beforeEach(() => {
  document.head.innerHTML = ''
})
const meta = (name: string) => document.head.querySelector(`meta[name="${name}"]`)?.getAttribute('content')
const canonical = () => document.head.querySelector('link[rel="canonical"]')?.getAttribute('href')

test('each address has its own title', () => {
  const addresses = [
    '/login',
    '/cookies',
    '/screenings/1',
    '/orders/1',
    '/tickets',
    '/account',
    '/door',
    '/admin/sales',
  ]
  const titles = [...addresses, '/admin/users', '/nope'].map((address) => metaFor(address).title)
  expect(titles.every(Boolean)).toBe(true)
  expect(new Set(titles).size).toBe(titles.length)
})

test('only what anyone can open is for search engines', () => {
  const indexed = ['/', '/login', '/cookies', '/screenings/1']
  const others = ['/orders/1', '/tickets', '/account', '/door', '/admin', '/admin/sales', '/pay/simulated/1', '/nope']
  expect(indexed.filter((address) => metaFor(address).index)).toEqual(indexed)
  expect(others.filter((address) => metaFor(address).index)).toEqual([])
})

test('an address that no page has says so', () => {
  for (const address of ['/nope', '/screenings/1/2', '/admin/nope']) {
    expect(metaFor(address).title).toBe(t.notFound.title)
  }
})

test('a private page takes back what a public one said of itself', () => {
  applyMeta({ index: true, description: 'On sale' })
  expect(document.title).toBe(t.meta.title)
  expect([meta('description'), meta('robots')]).toEqual(['On sale', 'index, follow'])
  expect(canonical()).toBe(window.location.href)

  applyMeta({ title: 'Mine' })
  expect(document.title).toBe('Mine · Seatline')
  expect([meta('description'), meta('robots')]).toEqual([t.meta.description, 'noindex'])
  expect(canonical()).toBeUndefined()
  expect(document.head.querySelectorAll('meta[name="robots"]')).toHaveLength(1)
})
