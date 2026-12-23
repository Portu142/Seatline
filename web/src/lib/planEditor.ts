import { t } from '../i18n'

/** `S` a seat, `A` an accessible seat, `_` nothing. */
export type PlanCell = 'S' | 'A' | '_'

/** The limits of the API's `HallPlan`; the size ones apply to the plan as drawn, before it removes empty edges. */
export const MAX_LINES = 20
export const MAX_COLUMNS = 30
const MAX_SEATS = 400

const hasSeats = (cells: string) => /[SA]/.test(cells)
const within = (value: number, max: number) => Math.min(max, Math.max(1, value))

/** What a new hall starts with: 8 rows of 12 seats and a central aisle. */
export const newPlan = (): string[] => Array<string>(8).fill('SSSSSS_SSSSSS')

/** The plan with another size. What stays keeps its paint; new cells are seats, except along an aisle. */
export function resize(plan: readonly string[], lines: number, columns: number): string[] {
  const [height, width] = [within(lines, MAX_LINES), within(columns, MAX_COLUMNS)]
  const kept = plan.slice(0, height).map((cells) => cells.slice(0, width).padEnd(width, hasSeats(cells) ? 'S' : '_'))
  const added = Array.from({ length: width }, (_, column) =>
    column < plan[0].length && isColumnEmpty(plan, column) ? '_' : 'S',
  ).join('')
  return [...kept, ...Array<string>(height - kept.length).fill(added)]
}

/** The plan with one cell changed, or the same plan when nothing changes. */
export function paint(plan: string[], line: number, column: number, cell: PlanCell): string[] {
  const cells = plan[line]
  if (cells?.[column] === undefined || cells[column] === cell) return plan
  const painted = [...plan]
  painted[line] = cells.slice(0, column) + cell + cells.slice(column + 1)
  return painted
}

export const isColumnEmpty = (plan: readonly string[], column: number) => plan.every((cells) => cells[column] === '_')

/** Makes a line an aisle, or fills it with seats when it already is one. */
export function toggleLine(plan: readonly string[], line: number): string[] {
  return plan.map((cells, l) => (l === line ? (hasSeats(cells) ? '_' : 'S').repeat(cells.length) : cells))
}

/** Makes a column an aisle, or fills it with seats when it already is one. */
export function toggleColumn(plan: readonly string[], column: number): string[] {
  const cell = isColumnEmpty(plan, column) ? 'S' : '_'
  return plan.map((cells) => cells.slice(0, column) + cell + cells.slice(column + 1))
}

/** Why the plan cannot be saved, or null. */
export function planProblem(plan: readonly string[]): string | null {
  const seats = plan.join('').replaceAll('_', '').length
  if (seats === 0) return t.halls.editor.noSeats
  return seats > MAX_SEATS ? t.halls.editor.tooManySeats(seats, MAX_SEATS) : null
}

export const samePlan = (a: readonly string[], b: readonly string[]) => a.join() === b.join()

/** Whether a value from outside, such as the browser's history, is a drawing the editor can open. */
export function isPlan(value: unknown): value is string[] {
  return (
    Array.isArray(value) &&
    value.length >= 1 &&
    value.length <= MAX_LINES &&
    value.every(
      (cells) =>
        typeof cells === 'string' &&
        /^[SA_]+$/.test(cells) &&
        cells.length <= MAX_COLUMNS &&
        cells.length === value[0].length,
    )
  )
}
