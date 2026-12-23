// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { clearDraft, draftKey, readDraft, writeDraft } from './hallDraft'

const KEY = draftKey('u1', '/admin/halls/new?from=h4')

beforeEach(() => sessionStorage.clear())
afterEach(() => vi.unstubAllGlobals())

test('a draft comes back only for its user and its address', () => {
  expect(writeDraft(KEY, { name: 'Dorada', plan: ['S_'] })).toBe(true)
  expect(readDraft(KEY)).toEqual({ name: 'Dorada', plan: ['S_'] })
  expect(readDraft(draftKey('u2', '/admin/halls/new?from=h4'))).toBeNull()
  expect(readDraft(draftKey('u1', '/admin/halls/new'))).toBeNull()
  clearDraft(KEY)
  expect(readDraft(KEY)).toBeNull()
})

test('what is stored is not trusted', () => {
  for (const stored of ['{', 'null', '7', '[]', '{"plan":["SX"]}', '{"plan":["S","SS"],"name":3}']) {
    sessionStorage.setItem(KEY, stored)
    expect(readDraft(KEY), stored).toBeNull()
  }
  sessionStorage.setItem(KEY, '{"plan":"S","name":"Dorada"}')
  expect(readDraft(KEY)).toEqual({ name: 'Dorada' })
})

test('storage that is full or blocked breaks nothing', () => {
  const full = {
    getItem: () => null,
    removeItem: vi.fn(),
    setItem: () => {
      throw new Error('quota')
    },
  }
  vi.stubGlobal('sessionStorage', full)
  expect(writeDraft(KEY, { name: 'x' })).toBe(false)
  expect(full.removeItem).toHaveBeenCalledWith(KEY)
  vi.stubGlobal('sessionStorage', undefined)
  expect(readDraft(KEY)).toBeNull()
  expect(writeDraft(KEY, { name: 'x' })).toBe(false)
})
