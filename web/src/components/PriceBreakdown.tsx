import { useEffect, useId, useRef, useState, type FormEvent } from 'react'
import { locale, t } from '../i18n'
import type { SeatRef } from '../lib/purchase'
import { couponAccepted, couponRejectionMessage, type Quote, type TicketTypeOption } from '../lib/pricing'

const euro = new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' })

interface PriceBreakdownProps {
  seats: SeatRef[]
  types: TicketTypeOption[]
  /** The chosen ticket type per seat id; a seat without an entry has the default type. */
  choices: Record<string, string>
  onChoose: (seatId: string, typeId: string) => void
  quote: Quote | undefined
  /** Shown as the total while there is no quote yet (or the quote failed). */
  fallbackTotal?: string
  /** The code the person applied, accepted or not. */
  couponCode: string | null
  onApplyCoupon: (code: string) => void
  onRemoveCoupon: () => void
}

/** Ticket type per seat, the coupon field and the priced totals of a held order. */
export function PriceBreakdown({
  seats,
  types,
  choices,
  onChoose,
  quote,
  fallbackTotal,
  couponCode,
  onApplyCoupon,
  onRemoveCoupon,
}: PriceBreakdownProps) {
  const id = useId()
  const [draft, setDraft] = useState(couponCode ?? '')
  const defaultTypeId = (types.find((type) => type.isDefault) ?? types[0])?.id ?? ''
  const lines = new Map(quote?.lines.map((line) => [line.seatId, line]))
  // A quote answers the code it was asked about; while a newer code is being checked, an older answer says nothing.
  const answered = couponCode !== null && quote?.couponCode === couponCode
  const accepted = couponAccepted(quote, couponCode)
  const rejection = answered ? quote?.couponRejection : null
  const total = quote ? euro.format(quote.total) : fallbackTotal

  // The field and the "applied" row replace each other, so focus is moved on purpose: to Remove once a code is
  // accepted, back to the field after removing it.
  const inputRef = useRef<HTMLInputElement>(null)
  const removeRef = useRef<HTMLButtonElement>(null)
  const focusNext = useRef<'remove' | 'input' | null>(null)
  useEffect(() => {
    if (accepted && focusNext.current === 'remove') removeRef.current?.focus()
    if (!accepted && focusNext.current === 'input') inputRef.current?.focus()
    if (accepted || focusNext.current === 'input' || answered) focusNext.current = null
  }, [accepted, answered])

  const apply = (event: FormEvent) => {
    event.preventDefault()
    const code = draft.trim().toUpperCase()
    if (!code) return
    focusNext.current = 'remove'
    onApplyCoupon(code)
  }

  const remove = () => {
    setDraft('')
    onRemoveCoupon()
    if (accepted) focusNext.current = 'input'
    else inputRef.current?.focus()
  }

  const removeButton = (
    <button
      ref={removeRef}
      type="button"
      onClick={remove}
      className="shrink-0 text-sm font-medium underline underline-offset-4"
    >
      {t.pricing.couponRemove}
    </button>
  )

  return (
    <div className="space-y-4">
      <ul className="space-y-3">
        {seats.map((seat) => {
          const selectId = `${id}-type-${seat.id}`
          const typeId = choices[seat.id] ?? defaultTypeId
          const chosen = types.find((type) => type.id === typeId)
          const line = lines.get(seat.id)
          return (
            <li key={seat.id}>
              <div className="flex items-center gap-2">
                <span
                  aria-hidden="true"
                  className="shrink-0 rounded-sm bg-ticket px-1.5 py-0.5 font-display text-lg text-on-ticket"
                >
                  {t.screening.seatName(seat.row, seat.number)}
                </span>
                <label htmlFor={selectId} className="sr-only">
                  {t.pricing.ticketTypeFor(seat.row, seat.number)}
                </label>
                <select
                  id={selectId}
                  value={typeId}
                  onChange={(event) => onChoose(seat.id, event.target.value)}
                  className="field min-w-0 flex-1 py-1.5 text-sm"
                >
                  {types.map((type) => (
                    <option key={type.id} value={type.id}>
                      {type.name}
                    </option>
                  ))}
                </select>
                {line && <span className="shrink-0 text-sm tabular-nums">{euro.format(line.listPrice)}</span>}
              </div>
              {chosen?.requiresProof && <p className="mt-1 text-xs text-ink-soft">{t.pricing.proofHint}</p>}
            </li>
          )
        })}
      </ul>

      <div>
        {accepted ? (
          <p className="flex items-center justify-between gap-3 text-sm">
            <span>{t.pricing.couponApplied(couponCode ?? "")}</span>
            {removeButton}
          </p>
        ) : (
          <form onSubmit={apply} noValidate>
            <label htmlFor={`${id}-coupon`} className="block text-sm text-ink-soft">
              {t.pricing.couponLabel}
            </label>
            <div className="mt-1 flex gap-2">
              <input
                id={`${id}-coupon`}
                ref={inputRef}
                type="text"
                value={draft}
                onChange={(event) => setDraft(event.target.value)}
                maxLength={30}
                autoCapitalize="characters"
                autoComplete="off"
                spellCheck={false}
                aria-invalid={rejection ? true : undefined}
                aria-describedby={rejection ? `${id}-coupon-error` : undefined}
                className="field min-w-0 flex-1 py-1.5 text-sm uppercase"
              />
              <button type="submit" className="btn-secondary shrink-0 px-3 py-1.5 text-sm">
                {t.pricing.couponApply}
              </button>
              {couponCode !== null && removeButton}
            </div>
            {rejection && (
              <p id={`${id}-coupon-error`} role="alert" className="mt-1 text-sm text-alert">
                {couponRejectionMessage(rejection)}
              </p>
            )}
          </form>
        )}
      </div>

      <dl className="space-y-1 border-t border-rule pt-3 text-sm">
        {quote && quote.discount > 0 && (
          <>
            <div className="flex items-baseline justify-between">
              <dt className="text-ink-soft">{t.pricing.subtotal}</dt>
              <dd className="tabular-nums">{euro.format(quote.subtotal)}</dd>
            </div>
            <div className="flex items-baseline justify-between">
              <dt className="text-ink-soft">{t.pricing.discount}</dt>
              <dd className="tabular-nums">−{euro.format(quote.discount)}</dd>
            </div>
          </>
        )}
        <div className="flex items-baseline justify-between">
          <dt className="text-ink-soft">{t.screening.total}</dt>
          <dd aria-live="polite" className="font-display text-3xl">
            {total}
          </dd>
        </div>
      </dl>
    </div>
  )
}
