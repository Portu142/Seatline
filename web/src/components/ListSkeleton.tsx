interface Props {
  /** What is loading, for a screen reader. */
  label: string
  rows?: number
  className?: string
}

/** Stands in for a list while it loads: one pair of lines for each row. */
export function ListSkeleton({ label, rows = 4, className = 'mt-6' }: Props) {
  return (
    <div role="status" data-skeleton className={className}>
      <span className="sr-only">{label}</span>
      <div aria-hidden="true" className="divide-y divide-rule border-y border-rule motion-safe:animate-pulse">
        {Array.from({ length: rows }, (_, row) => (
          <div key={row} className="py-4">
            <div className="h-4 w-2/5 max-w-48 rounded-sm bg-paper-2" />
            <div className="mt-2 h-4 w-3/4 rounded-sm bg-paper-2" />
          </div>
        ))}
      </div>
    </div>
  )
}
