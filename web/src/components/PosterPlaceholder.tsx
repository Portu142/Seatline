interface PosterPlaceholderProps {
  title: string
  className?: string
}

function initials(title: string): string {
  return title
    .split(/\s+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((word) => word[0])
    .join('')
    .toUpperCase()
}

export function PosterPlaceholder({ title, className = 'h-16 w-11' }: PosterPlaceholderProps) {
  return (
    <div
      aria-hidden="true"
      className={`flex items-center justify-center rounded-md bg-gradient-to-br from-velvet-600 to-ink-800 text-sm font-bold text-gold-400 ${className}`}
    >
      {initials(title)}
    </div>
  )
}
