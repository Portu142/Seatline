import { useEffect } from 'react'
import { useLocation } from 'react-router'
import { applyMeta, metaFor } from '../lib/pageMeta'

/** Gives every address its title and description. It goes before the page, which may then say more of itself. */
export function AddressMeta() {
  const { pathname } = useLocation()
  useEffect(() => applyMeta(metaFor(pathname)), [pathname])
  return null
}
