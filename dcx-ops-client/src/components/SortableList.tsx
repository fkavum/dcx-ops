import { useEffect, useId, useRef, useSyncExternalStore, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react'

interface SortableListProps<T> {
  /** Lists with the same scope exchange entries. */
  scope: string
  items: T[]
  /** Unique within the scope. */
  keyOf: (item: T) => string
  /** For screen readers. */
  nameOf: (item: T) => string
  /** An entry, of this list or of another one of the scope, belongs at this place now: its index once it is there. */
  onMove: (key: string, index: number) => void
  /** Arrow up on the first entry (-1) or down on the last (1). */
  onLeave?: (key: string, direction: -1 | 1) => void
  /** Put the handle where it can be dragged. */
  children: (item: T, handle: ReactNode) => ReactNode
  /** Instead of entries; something can be dropped here too. */
  empty?: ReactNode
}

interface Drag {
  scope: string
  key: string
  /** Where it would go; null outside of every list. */
  target: { list: string; index: number } | null
}

// One drag at a time in the whole page, seen by every list, so that an entry can go from one to another.
let drag: Drag | null = null
let focusNext: string | null = null
const listeners = new Set<() => void>()
const drops = new Map<string, (key: string, index: number) => void>()

function setDrag(next: Drag | null) {
  drag = next
  listeners.forEach((listener) => listener())
}

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

function findTarget(scope: string, x: number, y: number): Drag['target'] {
  const list = document.elementFromPoint(x, y)?.closest<HTMLElement>(`[data-sort-scope="${CSS.escape(scope)}"]`)
  if (!list) return null
  const rows = [...list.children].filter((row): row is HTMLElement => row instanceof HTMLElement && row.dataset.sortKey !== undefined)
  const index = rows.findIndex((row) => {
    const { top, height } = row.getBoundingClientRect()
    return y < top + height / 2
  })
  return { list: list.dataset.sortList!, index: index < 0 ? rows.length : index }
}

/** Entries in an order the user gives them: dragged by a handle, or moved with the arrow keys while it has the focus. */
export function SortableList<T>({ scope, items, keyOf, nameOf, onMove, onLeave, children, empty }: SortableListProps<T>) {
  const id = useId()
  const element = useRef<HTMLDivElement>(null)
  const current = useSyncExternalStore(subscribe, () => drag)
  const dropAt = current?.scope === scope && current.target?.list === id ? current.target.index : undefined
  const keys = items.map(keyOf)

  useEffect(() => {
    drops.set(id, (key, index) => {
      const from = keys.indexOf(key)
      // The place was counted with the entry still at its old one.
      const to = from >= 0 && from < index ? index - 1 : index
      if (to !== from) onMove(key, to)
    })
    return () => void drops.delete(id)
  })

  // A moved entry can be a new element, but the next arrow key should move it on.
  useEffect(() => {
    if (focusNext === null || !keys.includes(focusNext)) return
    element.current?.querySelector<HTMLElement>(`:scope > [data-sort-key="${CSS.escape(focusNext)}"] .sortable-handle`)?.focus()
    focusNext = null
  })

  function press(key: string, event: PointerEvent<HTMLElement>) {
    if (event.button !== 0) return
    event.preventDefault()
    const handle = event.currentTarget
    handle.focus()
    handle.setPointerCapture(event.pointerId)
    const move = ({ clientX, clientY }: globalThis.PointerEvent) => {
      document.elementFromPoint(clientX, clientY)?.closest('[data-sort-key]')?.scrollIntoView({ block: 'nearest' })
      setDrag({ scope, key, target: findTarget(scope, clientX, clientY) })
    }
    const end = ({ type }: Event) => {
      handle.removeEventListener('pointermove', move)
      handle.removeEventListener('pointerup', end)
      handle.removeEventListener('pointercancel', end)
      const target = drag?.target
      setDrag(null)
      if (type === 'pointerup' && target) drops.get(target.list)?.(key, target.index)
    }
    handle.addEventListener('pointermove', move)
    handle.addEventListener('pointerup', end)
    handle.addEventListener('pointercancel', end)
  }

  function step(key: string, event: KeyboardEvent) {
    const direction = event.key === 'ArrowUp' ? -1 : event.key === 'ArrowDown' ? 1 : 0
    if (!direction) return
    event.preventDefault()
    const to = keys.indexOf(key) + direction
    if (to >= 0 && to < keys.length) {
      focusNext = key
      onMove(key, to)
    } else if (onLeave) {
      focusNext = key
      onLeave(key, direction)
    }
  }

  return (
    <div ref={element} data-sort-scope={scope} data-sort-list={id} data-drop-end={(items.length > 0 && dropAt === items.length) || undefined} className="sortable-list">
      {items.map((item, index) => {
        const key = keyOf(item)
        return (
          <div key={key} data-sort-key={key} data-drop={dropAt === index || undefined} data-dragged={(current?.scope === scope && current.key === key) || undefined}>
            {children(
              item,
              <button
                type="button"
                className="sortable-handle"
                aria-label={`Move ${nameOf(item)}`}
                title="Drag, or press the arrow keys"
                onPointerDown={(event) => press(key, event)}
                onKeyDown={(event) => step(key, event)}
              >
                <svg width="10" height="14" viewBox="0 0 10 14" fill="currentColor" aria-hidden>
                  {[2, 7, 12].flatMap((y) => [2.5, 7.5].map((x) => <circle key={`${x} ${y}`} cx={x} cy={y} r="1.2" />))}
                </svg>
              </button>,
            )}
          </div>
        )
      })}
      {items.length === 0 && <div data-drop={dropAt === 0 || undefined}>{empty}</div>}
    </div>
  )
}
