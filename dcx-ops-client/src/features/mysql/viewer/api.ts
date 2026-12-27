import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { api } from '../../../api/client'

// Twins of Features/Mysql/Viewer/ViewerContracts.cs.

export interface ViewerServer {
  version: string
  user: string
  pageSize: number
  maxRows: number
  timeoutSeconds: number
  databases: { name: string; isSystem: boolean }[]
}

export interface ViewerTable {
  name: string
  isView: boolean
  /** The server's estimate; null for a view. */
  rows: number | null
  bytes: number
  engine: string | null
  comment: string | null
}

export type RoutineKind = 'procedure' | 'function' | 'trigger' | 'event'

export interface ViewerRoutine {
  kind: RoutineKind
  name: string
  info: string
}

export interface ViewerObjects {
  tables: ViewerTable[]
  routines: ViewerRoutine[]
}

export interface ViewerColumn {
  name: string
  type: string
  nullable: boolean
  default: string | null
  extra: string
  key: string
  collation: string | null
  comment: string | null
  expression: string | null
}

export interface ViewerStructure {
  isView: boolean
  columns: ViewerColumn[]
  indexes: { name: string; unique: boolean; type: string; columns: string[] }[]
  foreignKeys: { name: string; columns: string[]; table: string; references: string[]; onUpdate: string; onDelete: string }[]
  createSql: string
}

export interface ResultColumn {
  name: string
  type: string
  numeric: boolean
  binary: boolean
}

/** Cut off, or binary: then text is "0x…". */
export interface SpecialCell {
  text: string
  /** Of the whole value, in characters, or in bytes when binary. */
  length: number
  cut: boolean
  binary: boolean
}

/** Numbers are strings too, so that no digit is lost. */
export type Cell = string | null | SpecialCell

export interface QueryResult {
  columns: ResultColumn[]
  rows: Cell[][]
  more: boolean
  milliseconds: number
}

export type FilterOperator = 'contains' | 'equal' | 'notEqual' | 'less' | 'lessOrEqual' | 'greater' | 'greaterOrEqual' | 'isNull' | 'isNotNull'

export interface RowFilter {
  column: string
  operator: FilterOperator
  value: string
}

export interface RowsRequest {
  database: string
  table: string
  offset: number
  limit: number
  sort: string | null
  descending: boolean
  filters: RowFilter[]
}

const path = (target: string, rest = '') => `/mysql/viewer/${encodeURIComponent(target)}${rest}`
const query = (values: Record<string, string>) => `?${new URLSearchParams(values)}`

// Not on window focus: each of them asks a server that may be far away. "Refresh" asks again.
const calm = { refetchOnWindowFocus: false, staleTime: 30_000 }

/** @param connect False: only what is known already. */
export const useViewerServer = (target: string | null, connect = true) =>
  useQuery({ ...calm, queryKey: ['mysql', 'viewer', target, 'server'], queryFn: ({ signal }) => api.get<ViewerServer>(path(target!), signal), enabled: !!target && connect })

export const useObjects = (target: string | null, database: string | null) =>
  useQuery({
    ...calm,
    queryKey: ['mysql', 'viewer', target, 'objects', database],
    queryFn: ({ signal }) => api.get<ViewerObjects>(path(target!, `/objects${query({ database: database! })}`), signal),
    enabled: !!target && !!database,
  })

export const useStructure = (target: string, database: string, table: string) =>
  useQuery({
    ...calm,
    queryKey: ['mysql', 'viewer', target, 'structure', database, table],
    queryFn: ({ signal }) => api.get<ViewerStructure>(path(target, `/structure${query({ database, table })}`), signal),
  })

export const useRoutine = (target: string, database: string, kind: RoutineKind, name: string) =>
  useQuery({
    ...calm,
    queryKey: ['mysql', 'viewer', target, 'routine', database, kind, name],
    queryFn: ({ signal }) => api.get<{ sql: string }>(path(target, `/routine${query({ database, kind, name })}`), signal),
  })

export const useRows = (target: string, request: RowsRequest) =>
  useQuery({
    ...calm,
    queryKey: ['mysql', 'viewer', target, 'rows', request],
    queryFn: ({ signal }) => api.post<QueryResult>(path(target, '/rows'), request, signal),
    placeholderData: keepPreviousData,
  })

/** Reads the whole table, so on a big one only when asked. */
export const useCount = (target: string, database: string, table: string, filters: RowFilter[], enabled: boolean) =>
  useQuery({
    ...calm,
    queryKey: ['mysql', 'viewer', target, 'count', database, table, filters],
    queryFn: ({ signal }) => countRows(target, database, table, signal, filters),
    enabled,
  })

export const countRows = (target: string, database: string, table: string, signal?: AbortSignal, filters: RowFilter[] = []) =>
  api.post<{ rows: number; milliseconds: number }>(path(target, '/count'), { database, table, filters }, signal)

export const getChecksum = (target: string, database: string, table: string, signal?: AbortSignal) =>
  api.post<{ checksum: string | null; milliseconds: number }>(path(target, '/checksum'), { database, table }, signal)

export const runSql = (target: string, request: { database: string | null; sql: string; limit: number }, signal?: AbortSignal) =>
  api.post<QueryResult>(path(target, '/sql'), request, signal)
