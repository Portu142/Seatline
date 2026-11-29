import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { useEffect, useRef } from 'react'
import { API_URL } from './api'
import type { SeatState } from './purchase'

export interface SeatChange {
  id: string
  state: SeatState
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

    let stopped = false
    connection
      .start()
      .then(() => {
        if (!stopped) return connection.invoke('Watch', screeningId)
      })
      .catch(() => {
        // Live updates are best effort; the page still works from its fetched seat map.
      })

    return () => {
      stopped = true
      if (connection.state === 'Connected') {
        connection.invoke('Unwatch', screeningId).catch(() => {})
      }
      connection.stop().catch(() => {})
    }
  }, [screeningId])
}
