import { useEffect, useRef } from 'react'
import { API_URL } from './api'
import type { SeatState } from './purchase'

export interface SeatChange {
  id: string
  state: SeatState
}

const FIRST_START_DELAYS_MS = [2_000, 5_000, 10_000]
const FIRST_START_STEADY_MS = 30_000
/** A first connection slower than this may have missed changes: its code is downloaded after the seat map. */
const LATE_MS = 1_000

/** Wait before retrying a first connection that failed `attempt + 1` times: 2 s, 5 s, 10 s, then every 30 s. */
export function firstStartDelayMs(attempt: number): number {
  return FIRST_START_DELAYS_MS[attempt] ?? FIRST_START_STEADY_MS
}

/**
 * Subscribes to live seat changes for one screening. `Watch` is sent on connect and on every
 * automatic reconnect (the server forgets groups when the connection drops); `onReconnect` lets
 * the page refetch the seat map to cover anything missed while offline.
 */
export function useSeatUpdates(
  screeningId: string,
  onChange: (changes: SeatChange[]) => void,
  onReconnect: () => void,
): void {
  const handlers = useRef({ onChange, onReconnect })
  useEffect(() => {
    handlers.current = { onChange, onReconnect }
  })

  useEffect(() => {
    let close: (() => void) | undefined
    let left = false
    const openedAt = Date.now()
    // Its code is as heavy as the page, which is of use before the live updates start.
    import('@microsoft/signalr').then(
      (signalr) => {
        if (!left) close = watch(signalr)
      },
      () => {
        // Live updates are best effort.
      },
    )

    const watch = ({ HubConnectionBuilder, LogLevel }: typeof import('@microsoft/signalr')) => {
      const connection = new HubConnectionBuilder()
        .withUrl(`${API_URL}/hubs/seats`)
        .withAutomaticReconnect()
        .configureLogging(LogLevel.Warning)
        .build()

      connection.on('SeatsChanged', (message: { screeningId: string; seats: SeatChange[] }) => {
        if (message.screeningId === screeningId) handlers.current.onChange(message.seats)
      })
      connection.onreconnected(() => {
        connection.invoke('Watch', screeningId).catch(() => {})
        handlers.current.onReconnect()
      })

      // withAutomaticReconnect only covers a connection that was up once; a first start that fails (API down, network
      // blip) is retried here with a backoff until it connects or the page goes away.
      let stopped = false
      let retryTimer: number | undefined
      const connect = (attempt: number) => {
        connection
          .start()
          .then(async () => {
            if (stopped) return
            await connection.invoke('Watch', screeningId)
            // A late first connect may have missed changes since the page fetched its seat map.
            if ((attempt > 0 || Date.now() - openedAt > LATE_MS) && !stopped) handlers.current.onReconnect()
          })
          .catch(() => {
            // Live updates are best effort; the page still works from its fetched seat map meanwhile.
            if (stopped || connection.state !== 'Disconnected') return
            retryTimer = window.setTimeout(() => connect(attempt + 1), firstStartDelayMs(attempt))
          })
      }
      connect(0)

      return () => {
        stopped = true
        window.clearTimeout(retryTimer)
        if (connection.state === 'Connected') {
          connection.invoke('Unwatch', screeningId).catch(() => {})
        }
        connection.stop().catch(() => {})
      }
    }

    return () => {
      left = true
      close?.()
    }
  }, [screeningId])
}
