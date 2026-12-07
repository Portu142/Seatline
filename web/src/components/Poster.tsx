import { useState } from 'react'
import { t } from '../i18n'
import { PosterPlaceholder } from './PosterPlaceholder'

/** Every size keeps the posters' 2:3 ratio; width and height are reserved up front so nothing shifts on load. */
const sizes = {
  sm: { width: 44, height: 66, box: 'h-16.5 w-11' },
  md: { width: 96, height: 144, box: 'h-30 w-20 sm:h-36 sm:w-24' },
  lg: { width: 160, height: 240, box: 'h-60 w-40' },
} as const

interface PosterProps {
  title: string
  posterUrl: string | null
  size: keyof typeof sizes
  className?: string
  /** Eager only for posters visible on first paint (the top of the billboard). */
  loading?: 'eager' | 'lazy'
}

/** A movie's poster, or its initials placeholder when it has none or the image fails to load. */
export function Poster({ title, posterUrl, size, className = '', loading = 'lazy' }: PosterProps) {
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  const { width, height, box } = sizes[size]

  if (!posterUrl || failedUrl === posterUrl) {
    return <PosterPlaceholder title={title} className={`${box} ${className}`} />
  }

  return (
    <img
      src={posterUrl}
      alt={t.poster.alt(title)}
      width={width}
      height={height}
      loading={loading}
      decoding="async"
      onError={() => setFailedUrl(posterUrl)}
      className={`${box} rounded-sm object-cover ring-1 ring-rule ${className}`}
    />
  )
}
