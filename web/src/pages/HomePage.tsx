import { SeatGridPreview } from '../components/SeatGridPreview'
import { t } from '../i18n'

const legend = [
  { label: t.home.free, swatch: 'border-ink-soft' },
  { label: t.home.yours, swatch: 'border-ticket bg-ticket' },
  {
    label: t.home.held,
    swatch: 'border-ink-soft bg-[repeating-linear-gradient(135deg,var(--ink-soft)_0_1.5px,transparent_1.5px_4px)]',
  },
  { label: t.home.sold, swatch: 'border-sold bg-sold' },
]

export function HomePage() {
  return (
    <div className="py-12 sm:py-16">
      <section aria-labelledby="hero-title" className="max-w-3xl">
        <h1 id="hero-title" className="font-display text-[clamp(3.25rem,9vw,7rem)]">
          {t.home.title}
        </h1>
        <p className="mt-6 max-w-xl text-lg text-ink-soft">{t.home.lede}</p>
      </section>

      <section aria-label={t.home.hall} className="mx-auto mt-16 max-w-3xl">
        <SeatGridPreview />
        <ul
          className="mt-6 flex flex-wrap justify-center gap-x-6 gap-y-2 text-sm text-ink-soft"
          aria-label={t.home.key}
        >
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
        <p className="mt-4 text-center text-sm text-ink-soft">{t.home.comingSoon}</p>
      </section>
    </div>
  )
}
