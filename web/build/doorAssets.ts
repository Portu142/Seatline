import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import type { Plugin } from 'vite'

/** The files that the door needs to open without a connection, for public/door-sw.js. */
export interface DoorAssets {
  /** Changes when any of the files does. */
  version: string
  /** What the page itself needs. */
  page: string[]
  /** What the QR reader needs, which the page loads when the camera starts. */
  reader: string[]
}

export const DOOR_ASSETS = 'door-assets.json'

const DOOR_PAGE = '/src/pages/DoorPage.tsx'
/** Files of public/ that the page asks for. */
const PUBLIC_FILES = ['favicon.svg']

interface Chunk {
  type: 'chunk'
  isEntry: boolean
  facadeModuleId: string | null
  imports: string[]
  dynamicImports: string[]
  viteMetadata?: { importedCss: Set<string>; importedAssets: Set<string> }
}
interface Asset {
  type: 'asset'
  source: string | Uint8Array
}
type Bundle = Record<string, Chunk | Asset>

/** Writes `door-assets.json`. The build fails if the door page or its reader is not where this looks for them. */
export function doorAssets(): Plugin {
  let publicDir = ''
  return {
    name: 'seatline-door-assets',
    apply: 'build',
    configResolved(config) {
      publicDir = config.publicDir
    },
    generateBundle: {
      order: 'post',
      handler(_options, output) {
        const bundle = output as unknown as Bundle
        const chunks = Object.entries(bundle).filter((one): one is [string, Chunk] => one[1].type === 'chunk')
        const entry = chunks.find(([, chunk]) => chunk.isEntry)?.[0]
        const door = chunks.find(([, chunk]) => chunk.facadeModuleId?.replaceAll('\\', '/').endsWith(DOOR_PAGE))?.[0]
        const html = bundle['index.html']
        if (!entry || !door || html?.type !== 'asset') return this.error('The door page is not in the build.')

        const main = filesOf(bundle, [entry])
        const own = filesOf(bundle, [door], false, main)
        const page = [...main, ...own]
        // Not what the main chunk loads later: that is every other page.
        const later = own.flatMap((file) => (bundle[file]?.type === 'chunk' ? bundle[file].dynamicImports : []))
        const reader = filesOf(bundle, later, true, page)
        if (!reader.some((file) => file.endsWith('.wasm'))) return this.error('The QR reader is not in the build.')

        const hash = createHash('sha256')
          .update(text(html))
          .update([...page, ...reader].join('\n'))
        // Their names carry no hash.
        for (const file of PUBLIC_FILES) hash.update(readFileSync(join(publicDir, file)))
        const address = (file: string) => `/${file}`
        const assets: DoorAssets = {
          version: hash.digest('hex').slice(0, 16),
          page: [...page, ...PUBLIC_FILES].map(address),
          reader: reader.map(address),
        }
        this.emitFile({ type: 'asset', fileName: DOOR_ASSETS, source: JSON.stringify(assets, null, 2) })
      },
    },
  }
}

const text = ({ source }: Asset) => (typeof source === 'string' ? source : new TextDecoder().decode(source))

/** What `roots` load, with their styles and fonts, apart from what is `known`. `dynamic` is what they load later too. */
function filesOf(bundle: Bundle, roots: string[], dynamic = false, known: string[] = []): string[] {
  const files = new Set<string>()
  const add = (file: string) => {
    if (files.has(file) || known.includes(file)) return
    files.add(file)
    const one = bundle[file]
    if (one?.type === 'chunk') {
      one.imports.forEach(add)
      if (dynamic) one.dynamicImports.forEach(add)
      one.viteMetadata?.importedCss.forEach(add)
      one.viteMetadata?.importedAssets.forEach(add)
    } else if (one && file.endsWith('.css')) {
      for (const [, path] of text(one).matchAll(/url\(["']?\/([^"')?#]+)/g)) if (path in bundle) add(path)
    }
  }
  roots.forEach(add)
  return [...files].sort()
}
