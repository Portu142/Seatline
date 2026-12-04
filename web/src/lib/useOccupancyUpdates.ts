import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { useEffect, useRef } from 'react'
import { API_URL, currentAccessToken } from './api'
import { firstStartDelayMs } from './useSeatUpdates'

/**
 * SignalR asks for the token on every negotiate and reconnect. Reading it on each call (never capturing it once)
 * keeps a long-lived door tab working after the access token has been refreshed.
 */
export function tokenFactory(read: () => Promise<string | null>): () => Promise<string> {
  return async () => (await read()) ?? ''
}

const accessTokenFactory = tokenFactory(currentAccessToken)

/**
 * Staff-only live occupancy: tells the page which screenings' counters changed so it can refetch them.
 * `WatchOccupancy` is sent on connect and on every automatic reconnect (the server forgets groups when the connection
 * drops); after a reconnect, or a late first connect, `onChange` fires for every watched screening to cover anything
 * missed while offline. The first start is retried with the same backoff as `useSeatUpdates`.
 */
export function useOccupancyUpdates(screeningIds: string[], onChange: (screeningId: string) => void): void {
  const handler = useRef(onChange)
  useEffect(() => {
    handler.current = onChange
  })

  // A stable key so a new array with the same ids doesn't reconnect.
  const key = [...new Set(screeningIds)].sort().join(',')

  useEffect(() => {
    const ids = key ? key.split(',') : []
    if (ids.length === 0) return

    const connection = new HubConnectionBuilder()
      .withUrl(`${API_URL}/hubs/seats`, { accessTokenFactory })
      .withAutomaticReconnect()
      .configureLogging(LogLevel.Warning)
      .build()

    const watchAll = () => Promise.all(ids.map((id) => connection.invoke('WatchOccupancy', id)))
    const refreshAll = () => ids.forEach((id) => handler.current(id))

    connection.on('OccupancyChanged', (message: { screeningId: string }) => {
      if (ids.includes(message.screeningId)) handler.current(message.screeningId)
    })
    connection.onreconnected(() => {
      watchAll().catch(() => {})
      refreshAll()
    })

    let stopped = false
    let retryTimer: number | undefined
    const connect = (attempt: number) => {
      connection
        .start()
        .then(async () => {
          if (stopped) return
          await watchAll()
          if (attempt > 0 && !stopped) refreshAll()
        })
        .catch(() => {
          // Live counters are best effort; the page still shows what it fetched (and refetches after each scan).
          if (stopped || connection.state !== 'Disconnected') return
          retryTimer = window.setTimeout(() => connect(attempt + 1), firstStartDelayMs(attempt))
        })
    }
    connect(0)

    return () => {
      stopped = true
      window.clearTimeout(retryTimer)
      if (connection.state === 'Connected') {
        for (const id of ids) connection.invoke('UnwatchOccupancy', id).catch(() => {})
      }
      connection.stop().catch(() => {})
    }
  }, [key])
}
