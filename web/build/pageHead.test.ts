import { createHash } from 'node:crypto'
import { describe, expect, test } from 'vitest'
import { contentPolicy, siteFrom } from './pageHead.ts'

describe('siteFrom', () => {
  test('takes the address of the site and drops what follows the domain', () => {
    expect(siteFrom({ VITE_SITE_URL: 'https://seatline.example/', VITE_API_URL: 'https://api.example/' })).toEqual({
      url: 'https://seatline.example',
      api: 'https://api.example',
    })
  })

  test('on Vercel it is the production domain', () => {
    expect(siteFrom({ VERCEL_PROJECT_PRODUCTION_URL: 'seatline.vercel.app' }).url).toBe('https://seatline.vercel.app')
  })

  test('is empty when nobody says it', () => {
    expect(siteFrom({ VITE_SITE_URL: '' })).toEqual({ url: '', api: 'http://localhost:8080' })
  })
})

describe('contentPolicy', () => {
  const code = "\n  document.title = 'x'\n"
  const policy = contentPolicy(
    `<script>${code}</script><script type="module" src="/a.js"></script>`,
    'https://api.example',
  )

  test('lets the inline script of the page run, and no other', () => {
    const hash = createHash('sha256').update(code).digest('base64')
    expect(policy).toContain(`script-src 'self' 'wasm-unsafe-eval' 'sha256-${hash}';`)
  })

  test('lets the page talk to the API and its live updates', () => {
    expect(policy).toContain("connect-src 'self' https://api.example wss://api.example;")
  })
})
