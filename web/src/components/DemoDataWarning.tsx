import { t } from '../i18n'

/** Shown by fields that would take real personal data; point their `aria-describedby` at `id`. */
export function DemoDataWarning({ id }: { id: string }) {
  return (
    <p id={id} className="mt-1 text-sm text-ink-soft">
      {t.demo.warning}
    </p>
  )
}
