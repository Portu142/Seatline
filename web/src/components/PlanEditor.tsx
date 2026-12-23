import {
  memo,
  useEffect,
  useId,
  useMemo,
  useRef,
  useState,
  type KeyboardEvent,
  type MouseEvent,
  type PointerEvent as ReactPointerEvent,
} from 'react'
import { t } from '../i18n'
import { GAP, SIZE, TOP } from '../lib/hallPlan'
import { seatsOf } from '../lib/halls'
import {
  MAX_COLUMNS,
  MAX_LINES,
  isColumnEmpty,
  paint,
  planProblem,
  resize,
  toggleColumn,
  toggleLine,
  type PlanCell,
} from '../lib/planEditor'
import { HallDrawing } from './HallDrawing'
import { seatPath } from './seatShape'

const text = t.halls.editor

/** From one cell to the next, in the units of the drawing. Aisles take as much as seats: they are painted too. */
const STEP = SIZE + GAP
/** Beside the cells, for the row letters, and as much on the other side. */
const MARGIN = STEP + 4
/** Where the first line starts, under the screen and the column numbers. */
const FIRST_LINE = TOP + STEP
/** CSS pixels per unit on a phone: a cell is 30 px there. HallDrawing keeps 24 px on wider screens. */
const PHONE_SCALE = 1.5
/** A pause this long after the last change, the new capacity is read out. */
const ANNOUNCE_AFTER_MS = 700

const TOOLS: readonly PlanCell[] = ['S', 'A', '_']

type Edit = (plan: string[]) => string[]

interface PlanEditorProps {
  /** One string per line, as the API gives it. */
  plan: string[]
  /** Several edits can come before the next render, so each is a function of the plan at that moment. */
  onChange: (edit: Edit) => void
  readOnly?: boolean
}

/** A line and a column. Line -1 holds the headers of the columns, and column -1 those of the lines. */
interface Place {
  line: number
  column: number
}

const placeOf = (target: EventTarget | null): Place | null => {
  const node = target instanceof Element ? target.closest('[data-place]') : null
  if (!node) return null
  const [line, column] = node.getAttribute('data-place')!.split(',').map(Number)
  return { line, column }
}

const isCell = ({ line, column }: Place) => line >= 0 && column >= 0

/** The cells from one to another in a straight line, without the first. A fast pointer skips the ones between. */
function cellsBetween(from: Place, to: Place): Place[] {
  const steps = Math.max(Math.abs(to.line - from.line), Math.abs(to.column - from.column))
  return Array.from({ length: steps }, (_, i) => ({
    line: Math.round(from.line + ((to.line - from.line) * (i + 1)) / steps),
    column: Math.round(from.column + ((to.column - from.column) * (i + 1)) / steps),
  }))
}

const xOf = (column: number) => MARGIN + column * STEP + GAP / 2
const yOf = (line: number) => FIRST_LINE + line * STEP + GAP / 2

/**
 * A hall's plan to paint on: the size, three tools and the grid. The grid is one tab stop, headers included, and the
 * arrow keys move inside it. Its events are handled once for all the cells, so a cell only draws again when it changes.
 */
export function PlanEditor({ plan, onChange, readOnly = false }: PlanEditorProps) {
  const uid = useId()
  const grid = useRef<SVGGElement>(null)
  const [tool, setTool] = useState<PlanCell>('S')
  /** The pointer that is painting; the others do nothing until it ends. */
  const [dragPointer, setDragPointer] = useState<number | null>(null)
  const dragging = dragPointer !== null
  const lastCell = useRef<Place | null>(null)
  const [focus, setFocus] = useState<Place>({ line: 0, column: 0 })
  /** The plan before a size field was touched: typing "12" goes through "1", which must lose nothing. */
  const resizing = useRef<{ side: 'lines' | 'columns'; from: string[] } | null>(null)

  const lines = plan.length
  const columns = plan[0].length
  const seats = useMemo(() => new Map(seatsOf(plan).map((seat) => [`${seat.line},${seat.column}`, seat])), [plan])
  const letters = useMemo(() => new Map([...seats.values()].map((seat) => [seat.line, seat.row])), [seats])
  const first = readOnly ? 0 : -1
  const active = {
    line: Math.min(Math.max(focus.line, first), lines - 1),
    column: Math.min(Math.max(focus.column, first), columns - 1),
  }
  const isActive = (line: number, column: number) => line === active.line && column === active.column

  const change = (edit: Edit) => {
    if (readOnly) return
    resizing.current = null
    onChange(edit)
  }
  const paintCells = (cells: Place[]) =>
    change((current) => cells.reduce((next, { line, column }) => paint(next, line, column, tool), current))

  const press = ({ line, column }: Place) => {
    if (line < 0) change((current) => toggleColumn(current, column))
    else if (column < 0) change((current) => toggleLine(current, line))
    else paintCells([{ line, column }])
  }

  const setSize = (side: 'lines' | 'columns', size: number) => {
    if (resizing.current?.side !== side) resizing.current = { side, from: plan }
    const { from } = resizing.current
    onChange(() => (side === 'lines' ? resize(from, size, from[0].length) : resize(from, from.length, size)))
  }

  const onPointerDown = (event: ReactPointerEvent) => {
    // A finger scrolls when it drags and paints when it taps, which arrives as a click.
    if (readOnly || event.pointerType === 'touch' || event.button !== 0 || !event.isPrimary) return
    if (dragging && event.pointerId !== dragPointer) return
    const place = placeOf(event.target)
    if (!place || !isCell(place)) return
    // A pen stays captured by the first cell, which would hide the ones it crosses.
    const target = event.target as Element
    if (target.hasPointerCapture?.(event.pointerId)) target.releasePointerCapture(event.pointerId)
    lastCell.current = place
    paintCells([place])
    setDragPointer(event.pointerId)
  }

  const onDragMove = (event: PointerEvent) => {
    // Another button can still be held when the main one is released, and then no pointerup comes.
    if ((event.buttons & 1) === 0) {
      setDragPointer(null)
      return
    }
    const place = grid.current?.contains(event.target as Node) ? placeOf(event.target) : null
    const cell = place && isCell(place) ? place : null
    const from = lastCell.current
    lastCell.current = cell
    if (!cell || (from && from.line === cell.line && from.column === cell.column)) return
    paintCells(from ? cellsBetween(from, cell) : [cell])
  }
  const dragMove = useRef(onDragMove)
  useEffect(() => {
    dragMove.current = onDragMove
  })

  useEffect(() => {
    if (dragPointer === null || readOnly) return
    const move = (event: PointerEvent) => {
      if (event.pointerId === dragPointer) dragMove.current(event)
    }
    const end = (event: PointerEvent) => {
      if (event.pointerId === dragPointer) setDragPointer(null)
    }
    window.addEventListener('pointermove', move)
    window.addEventListener('pointerup', end)
    window.addEventListener('pointercancel', end)
    return () => {
      window.removeEventListener('pointermove', move)
      window.removeEventListener('pointerup', end)
      window.removeEventListener('pointercancel', end)
    }
  }, [dragPointer, readOnly])

  const onClick = (event: MouseEvent) => {
    const place = placeOf(event.target)
    if (place) press(place)
  }

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.altKey || event.ctrlKey || event.metaKey) return
    const place = placeOf(event.target)
    if (!place) return
    if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault()
      if (!event.repeat) press(place)
      return
    }
    const next = { ...place }
    if (event.key === 'ArrowLeft') next.column--
    else if (event.key === 'ArrowRight') next.column++
    else if (event.key === 'ArrowUp') next.line--
    else if (event.key === 'ArrowDown') next.line++
    else if (event.key === 'Home') next.column = 0
    else if (event.key === 'End') next.column = columns - 1
    else return
    event.preventDefault()
    // Nothing is there at the edges, and the corner between both kinds of header has no button.
    grid.current?.querySelector<SVGGElement>(`[data-place="${next.line},${next.column}"]`)?.focus()
  }

  const capacity = t.screening.seatCount(seats.size)
  const problem = planProblem(plan)
  const message = problem ? `${capacity}. ${problem}` : capacity
  const [announced, setAnnounced] = useState('')
  const lastMessage = useRef(message)
  useEffect(() => {
    if (dragging || message === lastMessage.current) return
    const timer = setTimeout(() => {
      lastMessage.current = message
      setAnnounced(message)
    }, ANNOUNCE_AFTER_MS)
    return () => clearTimeout(timer)
  }, [dragging, message])

  const width = 2 * MARGIN + columns * STEP
  const layout = { width, height: FIRST_LINE + lines * STEP + GAP, minWidth: width * PHONE_SCALE, rows: [] }

  return (
    <div>
      {!readOnly && (
        <div className="flex flex-wrap items-start gap-x-8 gap-y-4">
          <div>
            <div className="flex gap-4">
              <SizeField
                label={text.rows}
                hintId={`${uid}-size`}
                size={lines}
                max={MAX_LINES}
                onSize={(size) => setSize('lines', size)}
                onDone={() => (resizing.current = null)}
              />
              <SizeField
                label={text.columns}
                hintId={`${uid}-size`}
                size={columns}
                max={MAX_COLUMNS}
                onSize={(size) => setSize('columns', size)}
                onDone={() => (resizing.current = null)}
              />
            </div>
            <p id={`${uid}-size`} className="mt-1 text-sm text-ink-soft">
              {text.sizeHint(MAX_LINES, MAX_COLUMNS)}
            </p>
          </div>
          <fieldset aria-describedby={`${uid}-tools`}>
            <legend className="text-sm font-medium">{text.tool}</legend>
            <div className="mt-1 flex flex-wrap gap-2">
              {TOOLS.map((option) => (
                <div key={option} className="relative">
                  <input
                    id={`${uid}-tool-${option}`}
                    type="radio"
                    name={`${uid}-tool`}
                    checked={tool === option}
                    onChange={() => setTool(option)}
                    className="peer absolute inset-0 size-full cursor-pointer opacity-0"
                  />
                  <label
                    htmlFor={`${uid}-tool-${option}`}
                    className="flex cursor-pointer items-center gap-2 rounded border-[1.5px] border-ink-soft px-3 py-2.5 text-sm font-medium peer-checked:border-ink peer-checked:bg-ink peer-checked:text-paper peer-hover:border-ink peer-focus-visible:outline-3 peer-focus-visible:outline-offset-2 peer-focus-visible:outline-ink"
                  >
                    <ToolSwatch tool={option} />
                    {text.tools[option]}
                  </label>
                </div>
              ))}
            </div>
          </fieldset>
        </div>
      )}
      {!readOnly && (
        <p id={`${uid}-tools`} className="mt-3 text-sm text-ink-soft">
          {text.toolHint}
        </p>
      )}

      <p className="mt-4 mb-2 font-medium">{capacity}</p>
      <p role="status" className="sr-only">
        {announced}
      </p>
      <p id={`${uid}-help`} className="sr-only">
        {readOnly ? text.readHelp : text.paintHelp}
      </p>
      <HallDrawing
        layout={layout}
        role="group"
        aria-label={text.plan}
        aria-describedby={`${uid}-help`}
        // Set before a pen touches the plan, so its drag paints; a finger's still scrolls.
        onPointerOver={(event) => {
          event.currentTarget.style.touchAction = event.pointerType === 'pen' && !readOnly ? 'none' : ''
        }}
        onPointerLeave={(event) => {
          event.currentTarget.style.touchAction = ''
        }}
      >
        <g
          ref={grid}
          className="select-none"
          onPointerDown={onPointerDown}
          onClick={onClick}
          onKeyDown={onKeyDown}
          onFocus={(event) => {
            const place = placeOf(event.target)
            if (place) setFocus(place)
          }}
        >
          {!readOnly &&
            Array.from({ length: columns }, (_, column) => (
              <Header
                key={column}
                line={-1}
                column={column}
                shown={String(column + 1)}
                label={isColumnEmpty(plan, column) ? text.fillColumn(column + 1) : text.emptyColumn(column + 1)}
                tabbable={isActive(-1, column)}
              />
            ))}
          {plan.map((cells, line) => {
            const letter = letters.get(line)
            return (
              <g key={line}>
                {readOnly ? (
                  <text {...headerText(-1, line)} aria-hidden="true">
                    {letter}
                  </text>
                ) : (
                  <Header
                    line={line}
                    column={-1}
                    shown={letter ?? '–'}
                    label={letter ? text.emptyRow(letter) : text.fillLine(line + 1)}
                    tabbable={isActive(line, -1)}
                  />
                )}
                {[...cells].map((cell, column) => (
                  <Cell
                    key={column}
                    line={line}
                    column={column}
                    cell={cell as PlanCell}
                    row={letter}
                    number={seats.get(`${line},${column}`)?.number}
                    tabbable={isActive(line, column)}
                    readOnly={readOnly}
                  />
                ))}
              </g>
            )
          })}
        </g>
      </HallDrawing>
    </div>
  )
}

const headerText = (column: number, line: number) => ({
  x: xOf(column) + SIZE / 2,
  y: yOf(line) + SIZE - 4.5,
  textAnchor: 'middle' as const,
  fontSize: line < 0 ? 8 : 10,
  fontWeight: 700,
  fill: 'var(--ink-soft)',
})

/** The ring of the seat map, around a cell or a header. */
function FocusRing({ x, y }: { x: number; y: number }) {
  return (
    <rect
      x={x - 1.5}
      y={y - 1.5}
      width={SIZE + 3}
      height={SIZE + 3}
      rx="4"
      fill="none"
      stroke="var(--ink)"
      strokeWidth="1.5"
      className="opacity-0 group-focus-visible:opacity-100"
    />
  )
}

interface HeaderProps extends Place {
  shown: string
  label: string
  tabbable: boolean
}

const Header = memo(function Header({ line, column, shown, label, tabbable }: HeaderProps) {
  const [x, y] = [xOf(column), yOf(line)]
  return (
    <g
      data-place={`${line},${column}`}
      role="button"
      tabIndex={tabbable ? 0 : -1}
      aria-label={label}
      className="group cursor-pointer outline-none"
    >
      <rect x={x - GAP / 2} y={y - GAP / 2} width={STEP} height={STEP} fill="transparent" />
      <rect
        x={x}
        y={y}
        width={SIZE}
        height={SIZE}
        rx="3"
        fill="var(--paper-2)"
        stroke="var(--ink-soft)"
        className="group-hover:stroke-ink"
      />
      <FocusRing x={x} y={y} />
      <text {...headerText(column, line)}>{shown}</text>
    </g>
  )
})

interface CellProps extends Place {
  cell: PlanCell
  /** The letter of its row and its number, when it is a seat. */
  row?: string
  number?: number
  tabbable: boolean
  readOnly: boolean
}

const Cell = memo(function Cell({ line, column, cell, row, number, tabbable, readOnly }: CellProps) {
  const [x, y] = [xOf(column), yOf(line)]
  const isSeat = row !== undefined && number !== undefined
  const hover = readOnly ? '' : 'group-hover:stroke-ink'
  return (
    <g
      data-place={`${line},${column}`}
      data-line={line}
      data-column={column}
      role="button"
      tabIndex={tabbable ? 0 : -1}
      aria-disabled={readOnly || undefined}
      aria-label={
        isSeat
          ? text.seatLabel(row, number, text.kinds[cell === 'A' ? 'A' : 'S'])
          : text.emptyLabel(line + 1, column + 1)
      }
      className={`group outline-none ${readOnly ? '' : 'cursor-pointer'}`}
    >
      <rect x={x - GAP / 2} y={y - GAP / 2} width={STEP} height={STEP} fill="transparent" />
      <FocusRing x={x} y={y} />
      {isSeat ? (
        <>
          <path d={seatPath(x, y)} fill="transparent" stroke="var(--ink-soft)" strokeWidth="1.3" className={hover} />
          <text
            x={x + SIZE / 2}
            y={y + (cell === 'A' ? 8.5 : 10.5)}
            textAnchor="middle"
            fontSize="7"
            fontWeight="600"
            fill="var(--ink)"
          >
            {number}
          </text>
          {cell === 'A' && <circle cx={x + SIZE / 2} cy={y + 11.2} r="1.6" fill="var(--ink-soft)" />}
        </>
      ) : (
        <rect
          x={x + 1}
          y={y + 1}
          width={SIZE - 2}
          height={SIZE - 2}
          rx="3"
          fill="none"
          // Dashed, as in the key of the tools, so it can be seen and is not taken for a seat.
          stroke={readOnly ? 'var(--rule)' : 'var(--ink-soft)'}
          strokeDasharray={readOnly ? undefined : '2.5 2'}
          className={hover}
        />
      )}
    </g>
  )
})

/** What the tool paints, as in the key of the seat map. */
function ToolSwatch({ tool }: { tool: PlanCell }) {
  const shape = 'flex h-[15px] w-4 items-center justify-center border-[1.5px] border-current'
  if (tool === '_') return <span aria-hidden="true" className={`${shape} rounded-[3px] border-dashed`} />
  return (
    <span aria-hidden="true" className={`${shape} rounded-t-[7px] rounded-b-[3px]`}>
      {tool === 'A' && <span className="block size-1 rounded-full bg-current" />}
    </span>
  )
}

interface SizeFieldProps {
  label: string
  hintId: string
  size: number
  max: number
  onSize: (size: number) => void
  /** The field lost the focus. */
  onDone: () => void
}

/** A number applied as it is typed. What is not a size yet, such as an empty field, stays until the focus leaves. */
function SizeField({ label, hintId, size, max, onSize, onDone }: SizeFieldProps) {
  const id = useId()
  const [typed, setTyped] = useState<string | null>(null)
  return (
    <div>
      <label htmlFor={id} className="text-sm font-medium">
        {label}
      </label>
      <input
        id={id}
        type="number"
        inputMode="numeric"
        min={1}
        max={max}
        className="field w-24"
        aria-describedby={hintId}
        value={typed ?? size}
        onChange={(event) => {
          setTyped(event.target.value)
          const next = Number.parseInt(event.target.value, 10)
          if (next >= 1) onSize(next)
        }}
        onBlur={() => {
          setTyped(null)
          onDone()
        }}
      />
    </div>
  )
}
