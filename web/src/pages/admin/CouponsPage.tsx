import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Dialog } from '../../components/Dialog'
import { LoadError } from '../../components/LoadError'
import { t } from '../../i18n'
import { clientErrorMessage, humanError, isClientError } from '../../lib/errors'
import {
  couponQueryKeys,
  couponsApi,
  couponValueText,
  formatExpiry,
  type AdminCoupon,
} from '../../lib/tariffs'
import { CouponForm } from './CouponForm'

type Editing = { kind: 'new' } | { kind: 'edit'; coupon: AdminCoupon } | null

export function CouponsPage() {
  const queryClient = useQueryClient()
  const [editing, setEditing] = useState<Editing>(null)
  const [actionError, setActionError] = useState<string | null>(null)

  const coupons = useQuery({ queryKey: couponQueryKeys.list, queryFn: couponsApi.list })

  const toggle = useMutation({
    mutationFn: (coupon: AdminCoupon) =>
      coupon.active ? couponsApi.deactivate(coupon.id) : couponsApi.activate(coupon.id),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: couponQueryKeys.list }),
    onError: (error) => setActionError(isClientError(error) ? clientErrorMessage(error) : humanError(error)),
  })

  const onToggle = (coupon: AdminCoupon) => {
    if (coupon.active && !window.confirm(t.coupons.confirmDeactivate(coupon.code))) return
    setActionError(null)
    toggle.mutate(coupon)
  }

  const actionClass = 'rounded-md px-2 py-1 text-sm font-medium hover:text-ink'
  const actions = (coupon: AdminCoupon) => (
    <>
      <button
        type="button"
        onClick={() => setEditing({ kind: 'edit', coupon })}
        aria-label={t.coupons.editLabel(coupon.code)}
        className={`${actionClass} text-ink`}
      >
        {t.coupons.editAction}
      </button>
      <button
        type="button"
        onClick={() => onToggle(coupon)}
        disabled={toggle.isPending}
        aria-label={coupon.active ? t.coupons.deactivateLabel(coupon.code) : t.coupons.activateLabel(coupon.code)}
        className={`${actionClass} ${coupon.active ? 'text-alert' : 'text-ink'} disabled:opacity-60`}
      >
        {coupon.active ? t.coupons.deactivateAction : t.coupons.activateAction}
      </button>
    </>
  )

  const kindText = (coupon: AdminCoupon) => (coupon.kind === 'Percent' ? t.coupons.kindPercent : t.coupons.kindAmount)
  const statusText = (coupon: AdminCoupon) => (coupon.active ? t.coupons.active : t.coupons.inactive)
  const expiryText = (coupon: AdminCoupon) => (coupon.expiresOn ? formatExpiry(coupon.expiresOn) : t.coupons.noExpiry)

  return (
    <section aria-labelledby="coupons-heading">
      <div className="flex items-center justify-between">
        <h2 id="coupons-heading" className="font-display text-4xl">
          {t.admin.coupons}
        </h2>
        <button type="button" onClick={() => setEditing({ kind: 'new' })} className="btn-primary">
          {t.coupons.add}
        </button>
      </div>

      {actionError && (
        <p role="alert" className="mt-4 alert">
          {actionError}
        </p>
      )}

      {coupons.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.coupons.loading}
        </p>
      )}
      {coupons.isError && (
        <LoadError className="mt-6 text-alert" error={coupons.error} onRetry={() => void coupons.refetch()} />
      )}
      {coupons.data && coupons.data.length === 0 && <p className="mt-6 text-ink-soft">{t.coupons.empty}</p>}
      {coupons.data && coupons.data.length > 0 && (
        <>
          <ul className="mt-4 divide-y divide-rule border-y border-rule md:hidden" aria-label={t.coupons.caption}>
            {coupons.data.map((coupon) => (
              <li key={coupon.id} className={`py-3 ${coupon.active ? '' : 'opacity-70'}`}>
                <p className="break-all font-medium text-ink">{coupon.code}</p>
                <p className="text-sm text-ink-soft">
                  {kindText(coupon)}
                  {' · '}
                  {couponValueText(coupon)}
                  {' · '}
                  {t.coupons.uses(coupon.uses, coupon.maxUses)}
                </p>
                <p className="text-sm text-ink-soft">
                  {t.coupons.expires}: {expiryText(coupon)}
                  {' · '}
                  {statusText(coupon)}
                </p>
                <div className="-ml-2 mt-1">{actions(coupon)}</div>
              </li>
            ))}
          </ul>
          <table className="mt-4 hidden w-full text-left text-sm md:table">
            <caption className="sr-only">{t.coupons.caption}</caption>
            <thead className="text-ink-soft">
              <tr className="border-b border-rule">
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.coupons.code}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.coupons.kind}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.coupons.value}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.coupons.usesColumn}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.coupons.expires}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.coupons.status}
                </th>
                <th scope="col" className="py-2 font-medium">
                  <span className="sr-only">{t.admin.actions}</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {coupons.data.map((coupon) => (
                <tr key={coupon.id} className={`border-b border-rule ${coupon.active ? '' : 'opacity-70'}`}>
                  <td className="py-2 pr-3 font-medium text-ink">{coupon.code}</td>
                  <td className="py-2 pr-3">{kindText(coupon)}</td>
                  <td className="py-2 pr-3">{couponValueText(coupon)}</td>
                  <td className="py-2 pr-3">{t.coupons.uses(coupon.uses, coupon.maxUses)}</td>
                  <td className="py-2 pr-3">{expiryText(coupon)}</td>
                  <td className="py-2 pr-3">{statusText(coupon)}</td>
                  <td className="py-2 text-right whitespace-nowrap">{actions(coupon)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </>
      )}

      <Dialog
        open={editing !== null}
        onClose={() => setEditing(null)}
        title={editing?.kind === 'edit' ? t.coupons.edit : t.coupons.add}
      >
        {editing && (
          <CouponForm
            key={editing.kind === 'edit' ? editing.coupon.id : 'new'}
            coupon={editing.kind === 'edit' ? editing.coupon : undefined}
            onDone={() => setEditing(null)}
          />
        )}
      </Dialog>
    </section>
  )
}
