import { useQuery } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import { pricingApi, type PricingSelection, type Quote, type SeatTypeChoice } from './pricing'
import type { MyHold } from './purchase'

/**
 * Ticket types, the per-seat choice, the applied coupon and the server's price for a live hold. `quoteFor` is the
 * endpoint that prices it (the hold quote online, the counter quote at the box office); `keyPrefix` keeps their
 * cached answers apart.
 */
export function useHoldPricing(
  hold: MyHold | null,
  quoteFor: (holdId: string, selection: PricingSelection) => Promise<Quote>,
  keyPrefix = 'quote',
) {
  const ticketTypes = useQuery({
    queryKey: ['ticketTypes'],
    queryFn: pricingApi.ticketTypes,
    staleTime: 10 * 60_000,
    enabled: hold !== null,
  })
  /** Ticket type per seat id; a seat without an entry has the default type. */
  const [typeChoices, setTypeChoices] = useState<Record<string, string>>({})
  /** The code the person applied (accepted or not); the quote says whether it counts. */
  const [coupon, setCoupon] = useState<string | null>(null)

  const defaultTypeId = (ticketTypes.data?.find((type) => type.isDefault) ?? ticketTypes.data?.[0])?.id
  const choices = useMemo(() => {
    const valid = new Set(ticketTypes.data?.map((type) => type.id))
    return Object.fromEntries(Object.entries(typeChoices).filter(([, typeId]) => valid.has(typeId)))
  }, [typeChoices, ticketTypes.data])
  const quoteSeats = useMemo<SeatTypeChoice[]>(
    () =>
      hold && defaultTypeId
        ? hold.seats.map((seat) => ({ seatId: seat.id, ticketTypeId: choices[seat.id] ?? defaultTypeId }))
        : [],
    [hold, defaultTypeId, choices],
  )
  const quoteHoldId = hold?.holdId
  const quote = useQuery({
    queryKey: [keyPrefix, quoteHoldId, quoteSeats, coupon],
    queryFn: () => quoteFor(quoteHoldId!, { seats: quoteSeats, couponCode: coupon }),
    enabled: quoteHoldId !== undefined && quoteSeats.length > 0,
    retry: false,
    // Keep the last total on screen while a change is priced, but never one from another hold.
    placeholderData: (previous, previousQuery) => (previousQuery?.queryKey[1] === quoteHoldId ? previous : undefined),
  })

  return {
    ticketTypes,
    choices,
    chooseType: (seatId: string, typeId: string) => setTypeChoices((current) => ({ ...current, [seatId]: typeId })),
    coupon,
    setCoupon,
    quoteSeats,
    quote,
  }
}
