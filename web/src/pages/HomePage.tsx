import { Link } from 'react-router'
import { useAuth } from '../auth/useAuth'
import { SeatGridPreview } from '../components/SeatGridPreview'

const legend = [
  { label: 'Free', swatch: 'border-ink-soft' },
  { label: 'Your seats', swatch: 'border-ticket bg-ticket' },
  {
    label: 'Someone is choosing',
    swatch: 'border-ink-soft bg-[repeating-linear-gradient(135deg,var(--ink-soft)_0_1.5px,transparent_1.5px_4px)]',
  },
  { label: 'Sold', swatch: 'border-sold bg-sold' },
]

export function HomePage() {
  const { user } = useAuth()

  return (
    <div className="py-12 sm:py-16">
      <section aria-labelledby="hero-title" className="max-w-3xl">
        <h1 id="hero-title" className="font-display text-[clamp(3.25rem,9vw,7rem)]">
          200 seats. One of them is yours.
        </h1>
        <p className="mt-6 max-w-xl text-lg text-ink-soft">
          Pick your seat on a live map of Hall 1, pay in seconds and walk in with a QR ticket that can&apos;t be copied.
        </p>
        <Link to={user ? '/account' : '/login'} className="btn-primary mt-8 inline-block px-6 py-3 text-base">
          {user ? 'Go to my account' : 'Try the demo'}
        </Link>
      </section>

      <section aria-label="Hall 1" className="mx-auto mt-16 max-w-3xl">
        <SeatGridPreview />
        <ul className="mt-6 flex flex-wrap justify-center gap-x-6 gap-y-2 text-sm text-ink-soft" aria-label="Key">
          {legend.map((item) => (
            <li key={item.label} className="flex items-center gap-2">
              <span
                aria-hidden="true"
                className={`block h-[15px] w-4 rounded-t-[7px] rounded-b-[3px] border-[1.5px] ${item.swatch}`}
              />
              {item.label}
            </li>
          ))}
        </ul>
        <p className="mt-4 text-center text-sm text-ink-soft">Choosing seats on this map opens in the next release.</p>
      </section>
    </div>
  )
}
