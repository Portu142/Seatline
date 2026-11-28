import { Link } from 'react-router'

export function NotFoundPage() {
  return (
    <section className="py-24">
      <h1 className="font-display text-6xl sm:text-7xl">This row doesn&apos;t exist</h1>
      <p className="mt-4 text-ink-soft">The page you asked for isn&apos;t here.</p>
      <Link to="/" className="btn-primary mt-8 inline-block">
        Go to the home page
      </Link>
    </section>
  )
}
