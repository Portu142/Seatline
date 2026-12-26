import { Component, type ReactNode } from 'react'
import { t } from '../i18n'

interface Props {
  children: ReactNode
  /**
   * Another value takes the error away: the address, so that moving to another page works. Left out, this is around
   * the whole site, so the error has to give itself the margins of the page.
   */
  resetKey?: string
}
interface State {
  failed: boolean
  resetKey: string | undefined
}

/** A page that breaks while it is drawn says so, instead of leaving the screen blank. */
export class ErrorBoundary extends Component<Props, State> {
  state: State = { failed: false, resetKey: this.props.resetKey }

  static getDerivedStateFromError(): Partial<State> {
    return { failed: true }
  }

  static getDerivedStateFromProps(props: Props, state: State): State | null {
    return props.resetKey === state.resetKey ? null : { failed: false, resetKey: props.resetKey }
  }

  render() {
    if (!this.state.failed) return this.props.children
    return (
      <section
        role="alert"
        className={`py-14 sm:py-20 ${this.props.resetKey === undefined ? 'mx-auto max-w-6xl px-4 sm:px-6' : ''}`}
      >
        <h1 className="font-display text-6xl sm:text-7xl">{t.crash.title}</h1>
        <p className="mt-6 max-w-prose text-ink-soft">{t.crash.body}</p>
        <div className="mt-8 flex flex-wrap items-center gap-3">
          <button type="button" onClick={() => window.location.reload()} className="btn-primary">
            {t.crash.reload}
          </button>
          {/* A whole load, not a route: what broke may be in memory. */}
          <a href="/" className="btn-secondary">
            {t.notFound.home}
          </a>
        </div>
      </section>
    )
  }
}
