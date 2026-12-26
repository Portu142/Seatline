import { readdirSync, readFileSync } from 'node:fs'
import { join } from 'node:path'
import { expect, test } from 'vitest'

test('every form takes zod from lib/zod.ts, which sets it up for the content policy', () => {
  const direct = readdirSync('src', { recursive: true, encoding: 'utf8' })
    .filter((file) => /\.tsx?$/.test(file) && !/lib[\\/]zod\.ts$/.test(file))
    .filter((file) => /from 'zod'/.test(readFileSync(join('src', file), 'utf8')))
  expect(direct).toEqual([])
})
