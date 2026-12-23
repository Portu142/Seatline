import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Dialog } from '../../components/Dialog'
import { LoadError } from '../../components/LoadError'
import { t } from '../../i18n'
import { clientErrorMessage, humanError, isClientError } from '../../lib/errors'
import { tariffName, tariffQueryKeys, tariffsApi, type AdminTicketType } from '../../lib/tariffs'
import { TariffForm } from './TariffForm'

type Editing = { kind: 'new' } | { kind: 'edit'; ticketType: AdminTicketType } | null

export function TariffsPage() {
  const queryClient = useQueryClient()
  const [editing, setEditing] = useState<Editing>(null)
  const [actionError, setActionError] = useState<string | null>(null)

  const types = useQuery({ queryKey: tariffQueryKeys.list, queryFn: tariffsApi.list })

  const toggle = useMutation({
    mutationFn: (type: AdminTicketType) =>
      type.active ? tariffsApi.deactivate(type.id) : tariffsApi.activate(type.id),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: tariffQueryKeys.list }),
    onError: (error) => setActionError(isClientError(error) ? clientErrorMessage(error) : humanError(error)),
  })

  const onToggle = (type: AdminTicketType) => {
    if (type.active && !window.confirm(t.tariffs.confirmDeactivate(tariffName(type)))) return
    setActionError(null)
    toggle.mutate(type)
  }

  const actionClass = 'rounded-md px-2 py-1 text-sm font-medium hover:text-ink'
  const actions = (type: AdminTicketType) => {
    const name = tariffName(type)
    return (
      <>
        <button
          type="button"
          onClick={() => setEditing({ kind: 'edit', ticketType: type })}
          aria-label={t.tariffs.editLabel(name)}
          className={`${actionClass} text-ink`}
        >
          {t.tariffs.editAction}
        </button>
        <button
          type="button"
          onClick={() => onToggle(type)}
          disabled={toggle.isPending || (type.isDefault && type.active)}
          title={type.isDefault ? t.tariffs.defaultHint : undefined}
          aria-label={type.active ? t.tariffs.deactivateLabel(name) : t.tariffs.activateLabel(name)}
          className={`${actionClass} ${type.active ? 'text-alert' : 'text-ink'} disabled:opacity-60`}
        >
          {type.active ? t.tariffs.deactivateAction : t.tariffs.activateAction}
        </button>
      </>
    )
  }

  const nameCell = (type: AdminTicketType) => (
    <>
      <span className="font-medium text-ink">{tariffName(type)}</span>
      {type.isDefault && <span className="ml-2 text-xs text-ink-soft">{t.tariffs.defaultBadge}</span>}
    </>
  )
  const statusText = (type: AdminTicketType) => (type.active ? t.tariffs.active : t.tariffs.inactive)
  const proofText = (type: AdminTicketType) => (type.requiresProof ? t.tariffs.proofRequired : t.tariffs.proofNone)

  return (
    <section aria-labelledby="tariffs-heading">
      <div className="flex items-center justify-between">
        <h2 id="tariffs-heading" className="font-display text-4xl">
          {t.admin.tariffs}
        </h2>
        <button type="button" onClick={() => setEditing({ kind: 'new' })} className="btn-primary">
          {t.tariffs.add}
        </button>
      </div>

      {actionError && (
        <p role="alert" className="mt-4 alert">
          {actionError}
        </p>
      )}

      {types.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.tariffs.loading}
        </p>
      )}
      {types.isError && (
        <LoadError className="mt-6 text-alert" error={types.error} onRetry={() => void types.refetch()} />
      )}
      {types.data && types.data.length === 0 && <p className="mt-6 text-ink-soft">{t.tariffs.empty}</p>}
      {types.data && types.data.length > 0 && (
        <>
          <ul className="mt-4 divide-y divide-rule border-y border-rule md:hidden" aria-label={t.tariffs.caption}>
            {types.data.map((type) => (
              <li key={type.id} className={`py-3 ${type.active ? '' : 'opacity-70'}`}>
                <p>{nameCell(type)}</p>
                <p className="text-sm text-ink-soft">
                  {t.tariffs.discountValue(type.discountPercent)}
                  {' · '}
                  {proofText(type)}
                  {' · '}
                  {statusText(type)}
                </p>
                <div className="-ml-2 mt-1">{actions(type)}</div>
              </li>
            ))}
          </ul>
          <table className="mt-4 hidden w-full text-left text-sm md:table">
            <caption className="sr-only">{t.tariffs.caption}</caption>
            <thead className="text-ink-soft">
              <tr className="border-b border-rule">
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.tariffs.name}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.tariffs.discount}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.tariffs.proof}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.tariffs.status}
                </th>
                <th scope="col" className="py-2 font-medium">
                  <span className="sr-only">{t.admin.actions}</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {types.data.map((type) => (
                <tr key={type.id} className={`border-b border-rule ${type.active ? '' : 'opacity-70'}`}>
                  <td className="py-2 pr-3">{nameCell(type)}</td>
                  <td className="py-2 pr-3">{t.tariffs.discountValue(type.discountPercent)}</td>
                  <td className="py-2 pr-3">{proofText(type)}</td>
                  <td className="py-2 pr-3">{statusText(type)}</td>
                  <td className="py-2 text-right whitespace-nowrap">{actions(type)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </>
      )}

      <Dialog
        open={editing !== null}
        onClose={() => setEditing(null)}
        title={editing?.kind === 'edit' ? t.tariffs.edit : t.tariffs.add}
      >
        {editing && (
          <TariffForm
            key={editing.kind === 'edit' ? editing.ticketType.id : 'new'}
            ticketType={editing.kind === 'edit' ? editing.ticketType : undefined}
            onDone={() => setEditing(null)}
          />
        )}
      </Dialog>
    </section>
  )
}
