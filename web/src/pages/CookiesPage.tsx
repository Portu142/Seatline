import { t } from '../i18n'
import { chooseStorage, useStorageChoice, type StorageChoice } from '../lib/storageChoice'

/** What the site keeps on the device, why and for how long, and the place to change the answer. */
export function CookiesPage() {
  const choice = useStorageChoice()
  const text = t.cookies
  const options: { value: StorageChoice; label: string; hint: string }[] = [
    { value: 'necessary', label: text.necessary, hint: text.necessaryHint },
    { value: 'all', label: text.accept, hint: text.acceptHint },
  ]
  return (
    <div className="max-w-3xl py-12">
      <h1 className="font-display text-5xl sm:text-6xl">{text.title}</h1>
      <p className="mt-6 max-w-prose text-ink-soft">{text.intro}</p>

      <fieldset className="mt-10">
        <legend className="font-display text-3xl">{text.choiceTitle}</legend>
        <div className="mt-3 divide-y divide-rule border-y border-rule">
          {options.map((option) => (
            <label key={option.value} className="flex cursor-pointer items-start gap-3 py-4">
              <input
                type="radio"
                name="storage-choice"
                checked={choice === option.value}
                onChange={() => chooseStorage(option.value)}
                className="mt-1 size-4 accent-ink"
              />
              <span>
                <span className="block font-medium">{option.label}</span>
                <span className="block text-sm text-ink-soft">{option.hint}</span>
              </span>
            </label>
          ))}
        </div>
      </fieldset>
      <p role="status" className="mt-3 text-sm text-ink-soft">
        {choice === null ? text.unanswered : text.saved}
      </p>

      {text.groups.map((group) => (
        <section key={group.title} className="mt-12">
          <h2 className="font-display text-3xl">{group.title}</h2>
          <dl className="mt-3 divide-y divide-rule border-y border-rule">
            {group.items.map((item) => (
              <div key={item.what} className="gap-x-6 py-4 sm:grid sm:grid-cols-[14rem_minmax(0,1fr)]">
                <dt className="font-medium">{item.what}</dt>
                <dd className="mt-1 text-sm text-ink-soft sm:mt-0">
                  {item.why} {item.until}
                </dd>
              </div>
            ))}
          </dl>
        </section>
      ))}
      <p className="mt-10 max-w-prose text-sm text-ink-soft">{text.payment}</p>
    </div>
  )
}
