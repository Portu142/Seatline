import { useQuery } from '@tanstack/react-query'
import { API_URL, ApiError } from './api'

export interface DemoStatus {
  publicDemo: boolean
  resetEveryHours: number | null
  nextResetAt: string | null
}

const OFF: DemoStatus = { publicDemo: false, resetEveryHours: null, nextResetAt: null }

/** The API looks once a minute whether a reset is due, so the new time is there this long after the old one. */
const RESET_GRACE_MS = 90_000

/** The longest delay a browser timer takes; a longer one fires at once. */
const MAX_TIMER_MS = 2 ** 31 - 1

export const demoApi = {
  /** A plain fetch, not `apiFetch`: the endpoint is anonymous, so no token goes out and no answer can sign anyone out. */
  status: async (): Promise<DemoStatus> => {
    const response = await fetch(`${API_URL}/api/demo`)
    if (!response.ok) throw new ApiError(response.status, response.statusText)
    return (await response.json()) as DemoStatus
  },
}

/**
 * Whether this is a public demo and when it resets next. Everything is off while loading and when the API cannot say.
 * Read again once, shortly after the reset time; a time that was already past when answered comes back as null.
 */
export function useDemo(): DemoStatus {
  const { data, dataUpdatedAt, errorUpdatedAt } = useQuery({
    queryKey: ['demo'],
    queryFn: () => demoApi.status(),
    refetchInterval: (query) => {
      const next = query.state.data?.nextResetAt
      if (!next) return false
      const wait = Date.parse(next) + RESET_GRACE_MS - Date.now()
      // Once the grace is over the same time is not asked about again.
      return wait > 0 ? Math.min(wait, MAX_TIMER_MS) : false
    },
    refetchIntervalInBackground: true,
  })

  if (data?.publicDemo !== true) return OFF
  // The time of the latest answer, good or bad, stands for "now".
  const passed = data.nextResetAt !== null && Date.parse(data.nextResetAt) <= Math.max(dataUpdatedAt, errorUpdatedAt)
  return passed ? { ...data, nextResetAt: null } : data
}
