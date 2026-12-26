import { expect, test } from 'vitest'
import { missingOffline } from './readiness'
import { dayList } from './testKit'

test('ready needs the store, the list, the page and the reader, and each one that is missing is named', async () => {
  const list = { ...(await dayList()), clockOffset: 0 }
  const saved = { page: true, reader: true }
  expect(missingOffline({ storeFailed: false, list }, saved)).toEqual([])
  expect(missingOffline({ storeFailed: true, list }, saved)).toEqual(['storage'])
  expect(missingOffline({ storeFailed: false, list: null }, saved)).toEqual(['list'])
  expect(missingOffline({ storeFailed: false, list }, { page: false, reader: true })).toEqual(['page'])
  expect(missingOffline({ storeFailed: false, list }, { page: true, reader: false })).toEqual(['reader'])
  expect(missingOffline({ storeFailed: true, list: null }, { page: false, reader: false })).toHaveLength(4)
})
