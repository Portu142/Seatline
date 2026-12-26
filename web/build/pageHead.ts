import { createHash } from 'node:crypto'
import type { HtmlTagDescriptor, Plugin } from 'vite'

/** What the head of the page needs from where the site is deployed. */
export interface Site {
  /** The public address of the web, without a trailing slash; empty when it is not known. */
  url: string
  /** The address of the API. */
  api: string
}

const origin = (address: string) => (URL.canParse(address) ? new URL(address).origin : '')

/** `VITE_SITE_URL` or, on Vercel, the production domain that it gives to every build. */
export function siteFrom(env: Record<string, string | undefined>): Site {
  const vercel = env.VERCEL_PROJECT_PRODUCTION_URL
  return {
    url: origin(env.VITE_SITE_URL || (vercel ? `https://${vercel}` : '')),
    api: origin(env.VITE_API_URL || 'http://localhost:8080'),
  }
}

/**
 * The content policy of the page. It travels in the page because only the build knows the address of the API and the
 * hash of the inline script, and so that both hosts share it. `frame-ancestors` is only valid in a header: see
 * nginx.conf and vercel.json.
 */
export function contentPolicy(html: string, api: string): string {
  const inline = [...html.matchAll(/<script>([\s\S]*?)<\/script>/g)].map(
    ([, code]) => `'sha256-${createHash('sha256').update(code).digest('base64')}'`,
  )
  return [
    "default-src 'self'",
    // WebAssembly is the QR reader of the door.
    ["script-src 'self' 'wasm-unsafe-eval'", ...inline].join(' '),
    // Inline styles are the emails that the box office previews: their frame inherits this policy.
    "style-src 'self' 'unsafe-inline'",
    // A film can have its poster on any site with https.
    "img-src 'self' data: blob: https:",
    "font-src 'self'",
    `connect-src 'self' ${api} ${api.replace(/^http/, 'ws')}`,
    "object-src 'none'",
    "base-uri 'none'",
    "form-action 'self'",
  ].join('; ')
}

const meta = (attrs: Record<string, string>): HtmlTagDescriptor => ({ tag: 'meta', attrs, injectTo: 'head' })

/**
 * Finishes the head of the built page: the content policy, the early connection to the API, the font that the first
 * screen uses and, when the public address is known, the absolute addresses that link previews ask for. It also writes
 * the sitemap, and the page again as 404.html for the host that answers unknown addresses with it.
 */
export function pageHead(site: Site): Plugin {
  return {
    name: 'seatline-page-head',
    apply: 'build',
    transformIndexHtml: {
      order: 'post',
      handler(html, { bundle }) {
        const font = Object.keys(bundle ?? {}).find((file) => /archivo-latin-wdth-normal-.*\.woff2$/.test(file))
        if (!font) throw new Error('The font of the first screen is not in the build.')
        const tags: HtmlTagDescriptor[] = [
          {
            tag: 'meta',
            attrs: { 'http-equiv': 'Content-Security-Policy', content: contentPolicy(html, site.api) },
            // Before anything it has a say in.
            injectTo: 'head-prepend',
          },
          { tag: 'link', attrs: { rel: 'preconnect', href: site.api, crossorigin: true }, injectTo: 'head' },
          {
            tag: 'link',
            attrs: { rel: 'preload', as: 'font', type: 'font/woff2', href: `/${font}`, crossorigin: true },
            injectTo: 'head',
          },
          meta({ property: 'og:image', content: `${site.url}/og.png` }),
          meta({ name: 'twitter:image', content: `${site.url}/og.png` }),
        ]
        if (site.url) tags.push(meta({ property: 'og:url', content: `${site.url}/` }))
        return { html, tags }
      },
    },
    generateBundle: {
      order: 'post',
      handler(_options, bundle) {
        const page = bundle['index.html']
        if (page?.type !== 'asset') return this.error('The page is not in the build.')
        this.emitFile({ type: 'asset', fileName: '404.html', source: page.source })
        const robots = ['User-agent: *', 'Allow: /']
        if (site.url) {
          robots.push('', `Sitemap: ${site.url}/sitemap.xml`)
          // The screenings come and go every day: they are found from the billboard.
          this.emitFile({
            type: 'asset',
            fileName: 'sitemap.xml',
            source: `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
  <url><loc>${site.url}/</loc><changefreq>daily</changefreq></url>
  <url><loc>${site.url}/login</loc></url>
  <url><loc>${site.url}/cookies</loc></url>
</urlset>
`,
          })
        }
        this.emitFile({ type: 'asset', fileName: 'robots.txt', source: robots.join('\n') + '\n' })
      },
    },
  }
}
