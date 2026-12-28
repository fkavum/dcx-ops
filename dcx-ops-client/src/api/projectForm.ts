import { useEffect, useRef, useState } from 'react'
import { ApiError } from './client'
import type { NotifyConfig } from './types'
import { sendProjectChange, useProjectChange, type ConfigPlace, type ProjectAnswer } from './projects'

type Fields = Record<string, unknown>

/** What the entries of the lists in a project are found by; the others have a "name". */
const listKeys: Record<string, string> = { start: 'mode', modes: 'id', newModes: 'id', scripts: 'id', repos: 'folder' }
const keyOf = (list: string, entry: Fields) => listKeys[list] ?? (list === 'environments' && 'environment' in entry ? 'environment' : 'name')

/** Defaults that are not "nothing". */
const defaults: Fields = { deployed: true, readySeconds: 60, notifyEnd: 'off' }

const isObject = (value: unknown): value is Fields => typeof value === 'object' && value !== null && !Array.isArray(value)
const isEmpty = (value: unknown) =>
  value === undefined || value === null || value === '' || (Array.isArray(value) && value.length === 0) || (isObject(value) && Object.keys(value).length === 0)
const isSame = (a: unknown, b: unknown) => (isEmpty(a) && isEmpty(b)) || JSON.stringify(a) === JSON.stringify(b)

/**
 * What to send, so that everything else in the file stays as it was written: only the fields that are different, and for something new only
 * what is not the default. Entries of a changed list are matched by their key, or by "was", the name an argument had. "env" and
 * "choiceLabels" go as a whole, as the API wants it.
 */
export function changedFields(before: object | null | undefined, after: object): Fields {
  const old = before as Fields | null | undefined
  const result: Fields = {}
  for (const [name, value] of Object.entries(after)) {
    const stored = old?.[name]
    if (isSame(stored, value) || (!old && value === (defaults[name] ?? false))) continue
    if (isEmpty(value)) result[name] = Array.isArray(value) ? [] : null
    else if (name !== 'env' && name !== 'choiceLabels' && isObject(value)) result[name] = changedFields(isObject(stored) ? stored : null, value)
    else if (Array.isArray(value) && value.every(isObject)) {
      result[name] = value.map((entry) => {
        const key = keyOf(name, entry)
        const same = Array.isArray(stored) ? (stored as Fields[]).find((other) => other[key] === (entry.was ?? entry[key])) : undefined
        return { ...changedFields(same, entry), [key]: entry[key] }
      })
    } else result[name] = value
  }
  return result
}

/** "notify" as the API of a project wants it: channels that are chosen no more must be sent as null, or they stay. */
export const toNotifyFields = (notify: NotifyConfig | null) => notify && { enabled: notify.enabled, channels: notify.channels ?? null }

interface ProjectFormOptions<T> {
  project: string | null
  /** Of the entry, or of the list for something new. */
  place: ConfigPlace
  isNew?: boolean
  /** Taken once; the form keeps its own values from then on. */
  initial: T
  /** The values as the API names them. Default: as they are. */
  toFields?: (values: T) => object
  /** Right after saving, while the pages are still being refreshed. For what may wait, use the promise of save(). */
  onSaved?: (answer: ProjectAnswer) => void
}

const CHECK_MS = 300

/**
 * Asks the backend whether something could be saved, shortly after the last change. Undefined: nothing to ask yet. The last answer stays until
 * there is a new one, so that messages do not flicker; "isCurrent" says whether it is about what is there now.
 */
export function useCheckedRequest<TRequest, TAnswer>(request: TRequest | undefined, send: (request: TRequest) => Promise<TAnswer>) {
  const [answer, setAnswer] = useState<{ sent: string; data?: TAnswer; error?: Error }>()
  const sent = request === undefined ? undefined : JSON.stringify(request)
  const sendRef = useRef(send)
  useEffect(() => {
    sendRef.current = send
  })

  useEffect(() => {
    if (sent === undefined) return
    let over = false
    const timer = window.setTimeout(() => {
      sendRef.current(JSON.parse(sent) as TRequest).then(
        (data) => !over && setAnswer({ sent, data }),
        (error: Error) => !over && setAnswer({ sent, error }),
      )
    }, CHECK_MS)
    return () => {
      over = true
      window.clearTimeout(timer)
    }
  }, [sent])

  const isCurrent = sent !== undefined && answer?.sent === sent
  return { data: answer?.data, error: sent === undefined ? undefined : answer?.error, isCurrent, isGood: isCurrent && !answer?.error }
}

/** The state of a form about something in a project: checked by the backend while it is typed, and sending only what changed. */
export function useProjectForm<T extends object>({ project, place, isNew = false, initial, toFields = (values) => values, onSaved }: ProjectFormOptions<T>) {
  const [start] = useState(initial)
  const [values, setValues] = useState(initial)
  const [touched, setTouched] = useState<string[]>([])
  const change = useProjectChange(onSaved)

  const form = changedFields(isNew ? null : toFields(start), toFields(values))
  const dirty = JSON.stringify(values) !== JSON.stringify(start)
  const check = useCheckedRequest(dirty ? { project, place, do: isNew ? ('add' as const) : ('update' as const), form, validateOnly: true } : undefined, sendProjectChange)

  // An error of saving counts until something is typed.
  const error = change.error ?? check.error
  const fields = error instanceof ApiError ? error.fields : []
  const matches = (field: string | null, path: string) => field === path || !!field?.startsWith(`${path}[`) || !!field?.startsWith(`${path}.`)

  return {
    values,
    /** What a PUT or POST gets; also for previews. */
    form,
    dirty,
    set(part: Partial<T>) {
      setValues((current) => ({ ...current, ...part }))
      setTouched((current) => [...new Set([...current, ...Object.keys(part)])])
      change.reset()
    },
    /** For the "error" of the input that shows this field and what is in it. In a new form only when it was typed in. */
    errorOf(path: string, touchedAs = path.split(/[.[]/)[0]): string | undefined {
      if (isNew && !change.error && !touched.includes(touchedAs)) return undefined
      return fields.find(({ field }) => matches(field, path))?.message
    },
    /** What stands in the way of saving; for the line next to the button. "shown": paths that have an input with its own error. */
    problem(shown: string[]): { message: string; isShown: boolean } | undefined {
      if (!error) return undefined
      const hidden = fields.find(({ field }) => !shown.some((path) => matches(field, path)))
      if (fields.length === 0 || hidden) return { message: hidden ? `${hidden.where || hidden.field || ''}${hidden.where || hidden.field ? ': ' : ''}${hidden.message}` : error.message, isShown: false }
      const name = fields[0].field?.replace(/\[\d+\]/g, '').split('.').at(-1)
      // "path is not set" says it already.
      return { message: name && !fields[0].message.startsWith(name) ? `${name}: ${fields[0].message}` : fields[0].message, isShown: true }
    },
    canSave: check.isGood,
    saving: change.isPending,
    save: (): Promise<ProjectAnswer> => change.mutateAsync({ project, place, do: isNew ? 'add' : 'update', form }),
  }
}
