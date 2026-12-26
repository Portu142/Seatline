import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { expect, test } from 'vitest'

const web = join(import.meta.dirname, '..')
const read = (file: string) => readFileSync(join(web, file), 'utf8')

const routes = [...read('src/App.tsx').matchAll(/\bpath="([^"*]+)"/g)].map(([, path]) => path)
const top = ['login', 'cookies', 'tickets', 'account', 'door', 'admin', 'screenings/:id', 'orders/:id']
top.push('pay/simulated/:orderId')
// The rest are the sections of the box office.
const addresses = ['/', ...new Set(routes.map((path) => (top.includes(path) ? `/${path}` : `/admin/${path}`)))].map(
  (path) => path.replace(/:\w+/g, '6f1c'),
)

const nginxPages = new RegExp(/location ~ (\^\/\(\(login.*\$) \{/.exec(read('nginx.conf'))![1])
const vercel = JSON.parse(read('vercel.json')) as {
  rewrites: { source: string }[]
  headers: { source: string; headers: { key: string; value: string }[] }[]
}
const vercelPages = vercel.rewrites.map(
  ({ source }) => new RegExp(`^${source.replace('/:path*', '(/.*)?').replace(/:\w+/g, '[^/]+')}$`),
)

test('the addresses are read from the app', () => {
  expect(routes).toEqual(expect.arrayContaining(top))
  expect(addresses.length).toBeGreaterThan(20)
})

test.each(addresses)('both hosts answer %s with the page', (address) => {
  expect(address).toMatch(nginxPages)
  // The home page is a file.
  if (address !== '/') expect(vercelPages.some((page) => page.test(address))).toBe(true)
})

test.each(['/nope', '/login/more', '/screenings', '/screenings/1/2', '/administrator', '/wp-admin.php'])(
  'neither host takes %s for a page',
  (address) => {
    expect(address).not.toMatch(nginxPages)
    expect(vercelPages.some((page) => page.test(address))).toBe(false)
  },
)

test('both hosts send the same security headers', () => {
  const nginx = [...read('security-headers.conf').matchAll(/^add_header (\S+) "(.*)" always;$/gm)]
  const all = vercel.headers.find((one) => one.source === '/(.*)')!.headers
  for (const [, key, value] of nginx) expect(all).toContainEqual({ key, value })
  expect(nginx).toHaveLength(5)
  const locations = read('nginx.conf')
    .split(/^ {2}location /m)
    .slice(1)
  for (const location of locations) expect(location).toContain('include /etc/nginx/snippets/security-headers.conf;')
})
