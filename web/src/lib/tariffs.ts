import { z } from './zod'
import { language, locale, t } from '../i18n'
import { apiFetch } from './api'
import { formatEuro } from './sales'

/** A ticket type as the box office sees it: both names, and whether it is on sale. */
export interface AdminTicketType {
  id: string
  name: string
  nameEs: string
  discountPercent: number
  requiresProof: boolean
  isDefault: boolean
  active: boolean
  sortOrder: number
}

export interface TicketTypeInput {
  name: string
  nameEs: string
  discountPercent: number
  requiresProof: boolean
  sortOrder: number
}

export const COUPON_KINDS = ['Percent', 'Amount'] as const
export type CouponKind = (typeof COUPON_KINDS)[number]

export interface AdminCoupon {
  id: string
  code: string
  kind: CouponKind
  value: number
  maxUses: number
  uses: number
  /** yyyy-MM-dd, inclusive; null when it never expires. */
  expiresOn: string | null
  active: boolean
}

export interface CouponInput {
  code: string
  kind: CouponKind
  value: number
  maxUses: number
  expiresOn: string | null
}

const tariffErrors = t.tariffForm.errors
const couponErrors = t.couponForm.errors

const whole = (message: string) => z.number(message).int(message)

/** Mirrors the API's ticket type rules. */
export const ticketTypeSchema = z.object({
  name: z.string().trim().min(1, tariffErrors.nameMissing).max(40, tariffErrors.nameTooLong),
  nameEs: z.string().trim().min(1, tariffErrors.nameEsMissing).max(40, tariffErrors.nameTooLong),
  discountPercent: whole(tariffErrors.discountRange)
    .min(0, tariffErrors.discountRange)
    .max(90, tariffErrors.discountRange),
  requiresProof: z.boolean(),
  sortOrder: whole(tariffErrors.sortOrder).min(0, tariffErrors.sortOrder),
})

export type TicketTypeFormValues = z.infer<typeof ticketTypeSchema>

const hasAtMostTwoDecimals = (value: number) => Math.abs(value * 100 - Math.round(value * 100)) < 1e-6

/** Mirrors the API's coupon rules. `expiresOn` is an empty string when left blank in a form. */
export const couponSchema = z
  .object({
    code: z
      .string()
      .trim()
      .toUpperCase()
      .regex(/^[A-Z0-9-]{3,20}$/, couponErrors.codeFormat),
    kind: z.enum(COUPON_KINDS, couponErrors.kindMissing),
    value: z.number(couponErrors.valueMissing),
    maxUses: whole(couponErrors.maxUsesRange).min(1, couponErrors.maxUsesRange).max(100_000, couponErrors.maxUsesRange),
    expiresOn: z.string().regex(/^(\d{4}-\d{2}-\d{2})?$/, couponErrors.expiresInvalid),
  })
  .superRefine((coupon, ctx) => {
    const valid =
      coupon.kind === 'Percent'
        ? Number.isInteger(coupon.value) && coupon.value >= 1 && coupon.value <= 90
        : coupon.value >= 0.5 && coupon.value <= 50 && hasAtMostTwoDecimals(coupon.value)
    if (!valid) {
      ctx.addIssue({
        code: 'custom',
        path: ['value'],
        message: coupon.kind === 'Percent' ? couponErrors.percentRange : couponErrors.amountRange,
      })
    }
  })

export type CouponFormValues = z.infer<typeof couponSchema>

export const tariffQueryKeys = { list: ['admin-ticket-types'] as const }
export const couponQueryKeys = { list: ['admin-coupons'] as const }

const json = (method: string, body?: unknown): RequestInit => ({
  method,
  body: body === undefined ? undefined : JSON.stringify(body),
})

export const tariffsApi = {
  list: () => apiFetch<AdminTicketType[]>('/api/admin/ticket-types'),
  create: (input: TicketTypeInput) => apiFetch<AdminTicketType>('/api/admin/ticket-types', json('POST', input)),
  update: (id: string, input: TicketTypeInput) =>
    apiFetch<AdminTicketType>(`/api/admin/ticket-types/${id}`, json('PUT', input)),
  deactivate: (id: string) => apiFetch<AdminTicketType>(`/api/admin/ticket-types/${id}/deactivate`, json('POST')),
  activate: (id: string) => apiFetch<AdminTicketType>(`/api/admin/ticket-types/${id}/activate`, json('POST')),
}

export const couponsApi = {
  list: () => apiFetch<AdminCoupon[]>('/api/admin/coupons'),
  create: (input: CouponInput) => apiFetch<AdminCoupon>('/api/admin/coupons', json('POST', input)),
  update: (id: string, input: CouponInput) => apiFetch<AdminCoupon>(`/api/admin/coupons/${id}`, json('PUT', input)),
  deactivate: (id: string) => apiFetch<AdminCoupon>(`/api/admin/coupons/${id}/deactivate`, json('POST')),
  activate: (id: string) => apiFetch<AdminCoupon>(`/api/admin/coupons/${id}/activate`, json('POST')),
}

/** The type's name in the page language. */
export function tariffName(type: Pick<AdminTicketType, 'name' | 'nameEs'>): string {
  return language === 'es' ? type.nameEs : type.name
}

/** "25 %" or "7.50 €", in the interface language. */
export function couponValueText(coupon: Pick<AdminCoupon, 'kind' | 'value'>): string {
  return coupon.kind === 'Percent' ? `${coupon.value} %` : formatEuro(coupon.value)
}

/** An inclusive yyyy-MM-dd calendar date, in the interface language (no time zone shift). */
export function formatExpiry(date: string): string {
  const [year, month, day] = date.split('-').map(Number)
  return new Date(Date.UTC(year, month - 1, day)).toLocaleDateString(locale, {
    day: 'numeric',
    month: 'short',
    year: 'numeric',
    timeZone: 'UTC',
  })
}
