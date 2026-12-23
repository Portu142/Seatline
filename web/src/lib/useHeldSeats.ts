import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { t } from '../i18n'
import { ApiError } from './api'
import { queryKeys } from './catalog'
import { remainingSeconds, serverOffsetMs } from './countdown'
import { isDemoRestarting } from './errors'
import { purchaseApi, type MyHold, type SeatMap as SeatMapData, type SeatMapSeat } from './purchase'
import {
  MAX_SEATS,
  applyTakenSeats,
  heldOutside,
  holdStillMine,
  loadSelection,
  saveSelection,
  toggleSeat,
} from './selection'
import { useSeatUpdates, type SeatChange } from './useSeatUpdates'

/** Row, then number ("AA" after "Z"). */
export const seatOrder = (a: SeatMapSeat, b: SeatMapSeat) =>
  a.row.length - b.row.length || a.row.localeCompare(b.row) || a.number - b.number

/** Epoch milliseconds, refreshed every second while `active`. */
function useNow(active: boolean): number {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    if (!active) return
    const timer = window.setInterval(() => setNow(Date.now()), 1000)
    return () => window.clearInterval(timer)
  }, [active])
  return active ? now : 0
}

interface HeldSeatsOptions {
  /** Whether the person is signed in: without it there is no hold to read. */
  signedIn: boolean
  /** Keep the selection in local storage so it survives a sign-in round trip (the public page does; the counter does not). */
  persistSelection: boolean
  /** The hold request came back 401. */
  onUnauthorized?: () => void
}

/**
 * Everything the seat map of one screening needs to choose and hold seats: the map and the person's hold, the
 * selection, live seat updates, the hold countdown and the hold request. Shared by the public screening page and
 * the counter's Sell tab.
 */
export function useHeldSeats(id: string, { signedIn, persistSelection, onUnauthorized }: HeldSeatsOptions) {
  const queryClient = useQueryClient()

  const seatMap = useQuery({ queryKey: queryKeys.seatMap(id), queryFn: () => purchaseApi.seatMap(id) })
  const myHold = useQuery({
    queryKey: queryKeys.myHold(id),
    queryFn: () => purchaseApi.myHold(id),
    enabled: signedIn,
  })

  const [selected, setSelected] = useState<string[]>(() => (persistSelection ? loadSelection(id) : []))
  const [notice, setNotice] = useState<string | null>(null)
  const [closedBySale, setClosedBySale] = useState(false)
  /** Seats of the hold request in flight: their live "held" updates are ours, not someone else's. */
  const pendingSeats = useRef<ReadonlySet<string>>(new Set())

  const hold = signedIn ? (myHold.data ?? null) : null
  const holdSeatIds = useMemo(() => new Set(hold?.seats.map((seat) => seat.id) ?? []), [hold])

  // Track the live hold during render (no effect needed): adopt its seats when arriving with an empty
  // selection (back from the payment page), and notice when a hold we had is gone.
  const [trackedHoldId, setTrackedHoldId] = useState<string | null>(null)
  if (hold && hold.holdId !== trackedHoldId) {
    setTrackedHoldId(hold.holdId)
    if (selected.length === 0) setSelected(hold.seats.map((seat) => seat.id))
  } else if (signedIn && myHold.data === null && trackedHoldId) {
    setTrackedHoldId(null)
    setSelected([])
    setNotice(t.screening.holdExpired)
  }

  useEffect(() => {
    if (persistSelection) saveSelection(id, selected)
  }, [id, selected, persistSelection])

  const seats = useMemo(() => seatMap.data?.seats ?? [], [seatMap.data])
  const seatsById = useMemo(() => new Map(seats.map((seat) => [seat.id, seat])), [seats])
  const mine = useMemo(() => {
    const ids = new Set(holdSeatIds)
    // The map flags seats of my holds; trust it unless my-hold already said I have none.
    if (signedIn && myHold.data !== null) for (const seat of seats) if (seat.heldByMe) ids.add(seat.id)
    return ids
  }, [holdSeatIds, seats, signedIn, myHold.data])
  const selectedSet = useMemo(() => new Set(selected), [selected])

  const seatName = useCallback(
    (seatId: string) => {
      const seat = seatsById.get(seatId)
      return seat ? t.screening.seatName(seat.row, seat.number) : seatId
    },
    [seatsById],
  )

  // Seats in my selection that someone else now holds or bought leave the selection, with a notice.
  // Runs whenever the map changes: on load (a selection restored after signing in) and on live updates.
  // Waits while my-hold is refetching: a seat held from my other tab is only known to be mine once it answers.
  const myHoldFetching = signedIn && myHold.isFetching
  useEffect(() => {
    if (!seatMap.data || myHoldFetching) return
    const taken = seatMap.data.seats
      .filter((seat) => seat.state !== 'available' && !mine.has(seat.id) && !pendingSeats.current.has(seat.id))
      .map((seat) => seat.id)
    const result = applyTakenSeats(selected, taken)
    if (result.dropped.length === 0) return
    setSelected(result.selected)
    setNotice(t.screening.taken(result.dropped.map((seatId) => seatName(seatId))))
  }, [seatMap.data, myHoldFetching, mine, selected, seatName])

  useSeatUpdates(
    id,
    (changes: SeatChange[]) => {
      const byId = new Map(changes.map((change) => [change.id, change.state]))
      queryClient.setQueryData<SeatMapData>(queryKeys.seatMap(id), (map) =>
        map
          ? {
              ...map,
              seats: map.seats.map((seat) => {
                const state = byId.get(seat.id)
                if (!state) return seat
                const ours = holdSeatIds.has(seat.id) || pendingSeats.current.has(seat.id)
                return { ...seat, state, heldByMe: state === 'held' && ours }
              }),
            }
          : map,
      )
      // Refetch my-hold when my hold lost a seat, or when a seat I do not know about became held: it may be a hold
      // I made in another tab, which must not read as "someone took your seat".
      if (
        signedIn &&
        (!holdStillMine(hold, changes) || heldOutside(new Set([...holdSeatIds, ...pendingSeats.current]), changes))
      ) {
        void queryClient.invalidateQueries({ queryKey: queryKeys.myHold(id) })
      }
    },
    () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.seatMap(id) })
      if (signedIn) void queryClient.invalidateQueries({ queryKey: queryKeys.myHold(id) })
    },
  )

  // How far the server clock is ahead of this device's, learnt when the hold was created (0 for a hold found on load).
  const [serverOffset, setServerOffset] = useState(0)
  const now = useNow(hold !== null)
  const remaining = hold && now > 0 ? remainingSeconds(hold.expiresAt, now, serverOffset) : null

  // The countdown reached zero: the hold is over for us even before the sweeper frees the seats.
  const expiredHoldId = remaining === 0 ? hold?.holdId : undefined
  useEffect(() => {
    if (!expiredHoldId) return
    queryClient.setQueryData<MyHold | null>(queryKeys.myHold(id), null)
    void queryClient.invalidateQueries({ queryKey: queryKeys.seatMap(id) })
  }, [expiredHoldId, id, queryClient])

  const holdMutation = useMutation({
    mutationFn: (seatIds: string[]) => purchaseApi.hold(id, seatIds),
    onMutate: (seatIds) => {
      pendingSeats.current = new Set(seatIds)
      setNotice(null)
    },
    onSuccess: (created) => {
      const next: MyHold = {
        holdId: created.holdId,
        seats: created.seats,
        expiresAt: created.expiresAt,
        pendingOrderId: null,
        pendingPaymentUrl: null,
      }
      queryClient.setQueryData<MyHold | null>(queryKeys.myHold(id), next)
      setServerOffset(serverOffsetMs(created.serverNow, Date.now()))
      setTrackedHoldId(created.holdId)
      setSelected(created.seats.map((seat) => seat.id))
    },
    onError: (error) => {
      if (error instanceof ApiError && error.status === 401 && onUnauthorized) {
        onUnauthorized()
      } else if (error instanceof ApiError && error.status === 409 && error.body && 'takenSeatIds' in error.body) {
        const result = applyTakenSeats(selected, error.takenSeatIds)
        setSelected(result.selected)
        setNotice(t.screening.taken(result.dropped.map((seatId) => seatName(seatId))))
      } else if (error instanceof ApiError && error.status === 409) {
        setClosedBySale(true)
        setNotice(null)
      } else {
        setNotice(isDemoRestarting(error) ? t.errors.demoRestarting : t.screening.holdFailed)
      }
    },
    onSettled: () => {
      pendingSeats.current = new Set()
      void queryClient.invalidateQueries({ queryKey: queryKeys.seatMap(id) })
    },
  })

  /** The chosen seats as map seats, in seat order. */
  const chosenSeats = selected
    .map((seatId) => seatsById.get(seatId))
    .filter((seat): seat is SeatMapSeat => seat !== undefined)
    .sort(seatOrder)
  const heldExactly =
    hold !== null && chosenSeats.length === holdSeatIds.size && chosenSeats.every((seat) => holdSeatIds.has(seat.id))

  /** Adds or removes a seat; notes when the limit is reached. */
  const toggle = (seatId: string) => {
    const result = toggleSeat(selected, seatId)
    setSelected(result.selected)
    setNotice(result.limitReached ? t.screening.limit(MAX_SEATS) : null)
  }

  return {
    seatMap,
    myHold,
    hold,
    holdSeatIds,
    selected,
    setSelected,
    selectedSet,
    chosenSeats,
    heldExactly,
    toggle,
    notice,
    setNotice,
    closedBySale,
    seats,
    mine,
    remaining,
    holdMutation,
  }
}
