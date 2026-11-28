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

/** Stand-in poster for movies without an image: a mint ticket stub with the title's initials. */
export function PosterPlaceholder({ title, className = 'h-16 w-11' }: PosterPlaceholderProps) {
  return (
    <div
      aria-hidden="true"
      className={`flex items-center justify-center rounded-sm bg-stub font-display text-xl text-[#1c2754] ${className}`}
    >
      {initials(title)}
    </div>
  )
}
