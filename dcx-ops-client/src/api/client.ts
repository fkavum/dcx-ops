/** Twin of EProblem.cs. features/status/problems.ts has an explanation and a next step for each. */
export type Problem =
  | 'hostConfig'
  | 'hostOffline'
  | 'sshNotSetUp'
  | 'hostNotTrusted'
  | 'hostKeyChanged'
  | 'keyRefused'
  | 'sshFailed'
  | 'targetConfig'
  | 'program'
  | 'docker'
  | 'container'
  | 'server'
  | 'login'
  | 'database'

/** What is wrong with one field of a form. */
export interface FieldError {
  /** Inside what was sent, as "command.program" or "args[1].default"; "" for all of it, null for something else. */
  field: string | null
  /** For people: "services/web/start/docker". */
  where: string
  message: string
}

/** Failed request; `message` is the backend's {"error": …} text and can be shown as it is. */
export class ApiError extends Error {
  status: number
  /** When it is one of the known ones. */
  problem?: Problem
  /** For a form that was refused. */
  fields: FieldError[]
  /** For something that cannot be removed: what still needs it. */
  usedBy: string[]

  constructor(status: number, message: string, { problem, fields = [], usedBy = [] }: Partial<Pick<ApiError, 'problem' | 'fields' | 'usedBy'>> = {}) {
    super(message)
    this.status = status
    this.problem = problem
    this.fields = fields
    this.usedBy = usedBy
  }
}

async function send<T>(method: string, path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  let response: Response
  try {
    response = await fetch(`/api${path}`, {
      method,
      headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
      signal,
    })
  } catch {
    if (signal?.aborted) throw new ApiError(0, 'Stopped.')
    throw new ApiError(0, 'DCX Ops is not running (no answer from the backend).')
  }

  const text = await response.text()
  if (!response.ok) {
    const { message, ...details } = readError(text)
    throw new ApiError(response.status, message ?? `${response.status} ${response.statusText}`, details)
  }
  return (text ? JSON.parse(text) : undefined) as T
}

function readError(text: string): { message?: string; problem?: Problem; fields?: FieldError[]; usedBy?: string[] } {
  try {
    const body = JSON.parse(text)
    // {"error"} is ours; {"errors": {field: [..]}} is what ASP.NET answers when a request body does not bind.
    return { message: body.error ?? (body.errors && Object.values(body.errors).flat().join(' ')) ?? body.title, problem: body.problem ?? undefined, fields: body.fields, usedBy: body.usedBy }
  } catch {
    return {}
  }
}

/** Paths are relative to /api: api.get<JobInfo[]>('/jobs'). */
export const api = {
  /** With a signal: aborting it also ends the work in the backend. */
  get: <T>(path: string, signal?: AbortSignal) => send<T>('GET', path, undefined, signal),
  post: <T>(path: string, body?: unknown, signal?: AbortSignal) => send<T>('POST', path, body, signal),
  put: <T>(path: string, body?: unknown) => send<T>('PUT', path, body),
  delete: <T = void>(path: string) => send<T>('DELETE', path),
}
