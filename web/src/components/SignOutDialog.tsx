import { t } from '../i18n'
import { Dialog } from './Dialog'

interface Props {
  /** Admissions still to be sent from this phone. The dialog is open while there are any. */
  waiting: number
  onStay: () => void
  onSignOut: () => void
}

/** Asks a member of the door staff before signing out of a phone with admissions to send. */
export function SignOutDialog({ waiting, onStay, onSignOut }: Props) {
  return (
    <Dialog open={waiting > 0} onClose={onStay} title={t.door.signOut.title}>
      <p>{t.door.signOut.waiting(waiting)}</p>
      <p className="mt-2 text-ink-soft">{t.door.signOut.stays(waiting)}</p>
      <div className="mt-6 flex flex-wrap justify-end gap-3">
        <button type="button" onClick={onStay} className="btn-secondary min-h-11">
          {t.door.signOut.stay}
        </button>
        <button type="button" onClick={onSignOut} className="btn-primary min-h-11">
          {t.layout.signOut}
        </button>
      </div>
    </Dialog>
  )
}
