import { useCallback, useEffect, useRef, useState } from 'react'
import { t } from '../i18n'

interface Props {
  /** Every QR read while the camera runs, with the time it was read (ms since epoch); repeats included (the caller filters duplicates). */
  onCode: (code: string, readAt: number) => void
  /** The reader is on this phone: a page without one of the browser's loads it now, while its files can be reached. */
  readerSaved?: boolean
}

type CameraState = 'idle' | 'starting' | 'running' | 'insecure' | 'denied' | 'missing' | 'failed'

/** The slice of the Barcode Detection API we use, native or from the polyfill. */
interface QrDetector {
  detect(source: HTMLVideoElement): Promise<{ rawValue: string }[]>
}

const SCAN_INTERVAL_MS = 150

/** The browser's own detector where it reads QR codes (Chrome on Android). */
async function nativeDetector(): Promise<QrDetector | null> {
  const Native = (globalThis as { BarcodeDetector?: NativeDetectorClass }).BarcodeDetector
  if (Native) {
    try {
      if ((await Native.getSupportedFormats()).includes('qr_code')) return new Native({ formats: ['qr_code'] })
    } catch {
      // The polyfill, then.
    }
  }
  return null
}

let polyfill: Promise<() => QrDetector> | null = null

/**
 * The `barcode-detector` ponyfill (ZXing compiled to WebAssembly), loaded once, with its .wasm served by us instead of a
 * CDN. `zxing-wasm` is pinned in package.json to the exact version barcode-detector depends on: bump the two together.
 */
function loadPolyfill(): Promise<() => QrDetector> {
  polyfill ??= importPolyfill().catch((error: unknown) => {
    polyfill = null
    throw error
  })
  return polyfill
}

async function importPolyfill(): Promise<() => QrDetector> {
  const [{ BarcodeDetector, prepareZXingModule }, { default: wasmUrl }] = await Promise.all([
    import('barcode-detector/ponyfill'),
    import('zxing-wasm/reader/zxing_reader.wasm?url'),
  ])
  await prepareZXingModule({
    overrides: { locateFile: (path: string, prefix: string) => (path.endsWith('.wasm') ? wasmUrl : prefix + path) },
    fireImmediately: true,
  })
  return () => new BarcodeDetector({ formats: ['qr_code'] })
}

interface NativeDetectorClass {
  new (options: { formats: string[] }): QrDetector
  getSupportedFormats(): Promise<string[]>
}

function cameraSupported(): boolean {
  return typeof navigator !== 'undefined' && typeof navigator.mediaDevices?.getUserMedia === 'function'
}

function failureState(error: unknown): CameraState {
  const name = error instanceof DOMException ? error.name : ''
  if (name === 'NotAllowedError' || name === 'SecurityError') return 'denied'
  if (name === 'NotFoundError' || name === 'OverconstrainedError' || name === 'NotReadableError') return 'missing'
  return 'failed'
}

/**
 * Camera QR reader. The camera starts only when staff tap "Start camera" (so the permission prompt comes on demand),
 * prefers the rear camera, and stops when the component unmounts or the tab is hidden (tap again to resume).
 */
export function QrScanner({ onCode, readerSaved = false }: Props) {
  const [state, setState] = useState<CameraState>(() => (window.isSecureContext ? 'idle' : 'insecure'))
  const videoRef = useRef<HTMLVideoElement>(null)
  const onCodeRef = useRef(onCode)
  useEffect(() => {
    onCodeRef.current = onCode
  })

  // The door's worker does not serve a page that was opened at another address, so it has to have the reader by itself
  // before the connection is lost.
  useEffect(() => {
    if (!readerSaved || !window.isSecureContext) return
    void nativeDetector()
      .then((native) => (native ? null : loadPolyfill()))
      .catch(() => undefined)
  }, [readerSaved])

  // One camera session at a time; bumping the id cancels whatever an older session was still setting up.
  const session = useRef({ id: 0, stream: null as MediaStream | null, timer: undefined as number | undefined })

  const stop = useCallback(() => {
    const current = session.current
    current.id += 1
    window.clearTimeout(current.timer)
    current.stream?.getTracks().forEach((track) => track.stop())
    current.stream = null
    if (videoRef.current) videoRef.current.srcObject = null
  }, [])

  const start = async () => {
    if (!window.isSecureContext) return setState('insecure')
    if (!cameraSupported()) return setState('missing')
    stop()
    const id = session.current.id
    setState('starting')
    try {
      const stream = await navigator.mediaDevices.getUserMedia({
        video: { facingMode: { ideal: 'environment' } },
        audio: false,
      })
      if (session.current.id !== id) {
        stream.getTracks().forEach((track) => track.stop())
        return
      }
      session.current.stream = stream
      const video = videoRef.current
      if (!video) return stop()
      video.srcObject = stream
      await video.play()
      const detector = (await nativeDetector()) ?? (await loadPolyfill())()
      if (session.current.id !== id) return
      setState('running')

      const scan = async () => {
        if (session.current.id !== id) return
        try {
          if (video.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA) {
            const [first] = await detector.detect(video)
            if (first?.rawValue && session.current.id === id) onCodeRef.current(first.rawValue, Date.now())
          }
        } catch {
          // A frame that can't be decoded; try the next one.
        }
        if (session.current.id === id) session.current.timer = window.setTimeout(scan, SCAN_INTERVAL_MS)
      }
      void scan()
    } catch (error) {
      if (session.current.id !== id) return
      stop()
      setState(failureState(error))
    }
  }

  const stopByUser = () => {
    stop()
    setState('idle')
  }

  useEffect(() => {
    const onVisibility = () => {
      if (!document.hidden) return
      stop()
      setState((current) => (current === 'running' || current === 'starting' ? 'idle' : current))
    }
    document.addEventListener('visibilitychange', onVisibility)
    return () => {
      document.removeEventListener('visibilitychange', onVisibility)
      stop()
    }
  }, [stop])

  const active = state === 'starting' || state === 'running'
  const message =
    state === 'insecure'
      ? t.door.cameraInsecure
      : state === 'denied'
        ? t.door.cameraDenied
        : state === 'missing'
          ? t.door.cameraMissing
          : state === 'failed'
            ? t.door.cameraFailed
            : null

  return (
    <div>
      <div className="relative aspect-[4/3] overflow-hidden rounded border-[1.5px] border-ink-soft bg-paper-2">
        <video
          ref={videoRef}
          muted
          playsInline
          aria-label={t.door.camera}
          className={`h-full w-full object-cover ${state === 'running' ? '' : 'invisible'}`}
        />
        {state === 'running' && (
          // Viewfinder corners, like the frame printed around a ticket's QR.
          <div aria-hidden="true" className="pointer-events-none absolute inset-[18%] rounded-sm">
            <span className="absolute top-0 left-0 h-6 w-6 border-t-4 border-l-4 border-ticket" />
            <span className="absolute top-0 right-0 h-6 w-6 border-t-4 border-r-4 border-ticket" />
            <span className="absolute bottom-0 left-0 h-6 w-6 border-b-4 border-l-4 border-ticket" />
            <span className="absolute right-0 bottom-0 h-6 w-6 border-r-4 border-b-4 border-ticket" />
          </div>
        )}
        {!active && (
          <div className="absolute inset-0 flex flex-col items-center justify-center gap-3 p-4 text-center">
            {message ? (
              <p role="alert" className="max-w-xs text-sm text-ink">
                {message}
              </p>
            ) : null}
            {state !== 'insecure' && (
              <button type="button" onClick={() => void start()} className="btn-primary">
                {t.door.startCamera}
              </button>
            )}
          </div>
        )}
        {state === 'starting' && (
          <p role="status" className="absolute inset-0 flex items-center justify-center text-sm text-ink-soft">
            {t.door.cameraStarting}
          </p>
        )}
      </div>
      {active && (
        <div className="mt-2 flex items-center justify-between gap-3">
          <p className="text-sm text-ink-soft">{t.door.cameraHelp}</p>
          <button type="button" onClick={stopByUser} className="btn-secondary shrink-0 py-1.5">
            {t.door.stopCamera}
          </button>
        </div>
      )}
    </div>
  )
}
