import { useEffect } from 'react'
import { t } from '../i18n'

export interface PageMeta {
  /** What the tab says before the name of the site; the home page has its own whole title. */
  title?: string
  description?: string
  /** Only what anyone can open is for search engines. */
  index?: boolean
}

const admin = (section?: string): PageMeta => ({ title: section ? `${section} · ${t.admin.title}` : t.admin.title })

/** What an address says of itself. A page that knows more, such as the film, adds it with `usePageMeta`. */
export function metaFor(pathname: string): PageMeta {
  const [first = '', second = '', third] = pathname.split('/').filter(Boolean)
  switch (first) {
    case '':
      return { description: t.meta.description, index: true }
    case 'login':
      return { title: t.login.title, description: t.meta.loginDescription, index: true }
    case 'cookies':
      return { title: t.cookies.title, description: t.meta.cookiesDescription, index: true }
    case 'screenings':
      return second && !third ? { title: t.meta.screening, index: true } : missing
    case 'orders':
      return second && !third ? { title: t.meta.order } : missing
    case 'pay':
      return { title: t.meta.payment }
    case 'tickets':
      return { title: t.tickets.title }
    case 'account':
      return { title: t.account.title }
    case 'door':
      return { title: t.layout.door }
    case 'admin': {
      const sections: Record<string, string> = {
        overview: t.admin.overview,
        sell: t.admin.sell,
        movies: t.admin.movies,
        screenings: t.admin.screenings,
        halls: t.admin.halls,
        occupancy: t.admin.occupancy,
        sales: t.admin.sales,
        orders: t.admin.orders,
        activity: t.admin.activity,
        emails: t.admin.emails,
        tariffs: t.admin.tariffs,
        coupons: t.admin.coupons,
        users: t.admin.users,
      }
      if (!second) return admin()
      return second in sections ? admin(sections[second]) : missing
    }
    default:
      return missing
  }
}
const missing: PageMeta = { title: t.notFound.title }

function setMeta(attribute: 'name' | 'property', key: string, content: string) {
  let tag = document.head.querySelector(`meta[${attribute}="${key}"]`)
  if (!tag) {
    tag = document.createElement('meta')
    tag.setAttribute(attribute, key)
    document.head.append(tag)
  }
  tag.setAttribute('content', content)
}

export function applyMeta({ title, description = t.meta.description, index = false }: PageMeta) {
  const whole = title ? `${title} · Seatline` : t.meta.title
  document.title = whole
  setMeta('name', 'description', description)
  setMeta('name', 'robots', index ? 'index, follow' : 'noindex')
  setMeta('property', 'og:title', whole)
  setMeta('property', 'og:description', description)

  const address = window.location.origin + window.location.pathname
  let canonical = document.head.querySelector<HTMLLinkElement>('link[rel="canonical"]')
  if (!index) canonical?.remove()
  else {
    if (!canonical) {
      canonical = document.createElement('link')
      canonical.rel = 'canonical'
      document.head.append(canonical)
    }
    canonical.href = address
  }
}

/** Says what this page is once it is known; nothing while `title` is undefined. */
export function usePageMeta(title: string | undefined, description?: string, index = false) {
  useEffect(() => {
    if (title) applyMeta({ title, description, index })
  }, [title, description, index])
}
