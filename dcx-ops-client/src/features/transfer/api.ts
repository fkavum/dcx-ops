import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client'

// Twins of Features/Transfer/TransferContracts.cs; the fields are explained there.

export interface ReviewItem {
  where: string
  value: string
  note: string
}

/** Left out, or missing in a file that was edited; not what the other PC did not have. */
export type ExportPart = 'sshKeys' | 's3' | 'notifications'

export interface ExportSummary {
  hosts: number
  projects: number
  scripts: number
  repos: number
  databases: number
  s3: boolean
  /** Of notifications. */
  channels: number
  keys: string[]
  knownHosts: number
  alias: string | null
  projectsRoot: string
  omitted: ExportPart[]
  review: ReviewItem[]
}

/** What the user leaves out. */
export interface ExportOptions {
  withoutSshKeys: boolean
  withoutS3: boolean
  withoutNotifications: boolean
}

export interface ImportRequest {
  path: string | null
  content: string | null
  projectsRoot: string | null
  createProjectsRoot: boolean
  sshDir: string | null
  keepOtherKeys: boolean
  fingerprint: string | null
}

export type Change = 'same' | 'new' | 'changed' | 'removed'

export interface FolderChoice {
  exported: string
  value: string
  exists: boolean
  problem: string | null
}

export interface ImportPreview {
  fingerprint: string
  exportedAt: string
  appVersion: string
  source: { os: 'macOs' | 'windows' | 'linux'; osDescription: string; computer: string; projectsRoot: string }
  contents: ExportSummary
  /** Parts the file does not hold; nothing of them changes here. `effect` says so. */
  omitted: { name: ExportPart; effect: string }[]
  problems: string[]
  hasSetup: boolean
  projectsRoot: FolderChoice
  sshDir: FolderChoice
  sshDirIsFixed: boolean
  sections: { name: string; state: Change; added: string[]; changed: string[]; removed: string[] }[]
  keys: { name: string; type: string; fingerprint: string; isDefault: boolean; state: Change }[]
  otherKeys: string[]
  knownHosts: Change
  alias: string | null
  aliasShells: string[]
  foldersFound: string[]
  foldersMissing: string[]
  review: ReviewItem[]
}

export interface ImportStep {
  title: string
  state: 'done' | 'unchanged' | 'failed' | 'skipped'
  detail: string | null
}

export interface ImportResult {
  ok: boolean
  steps: ImportStep[]
  todo: { text: string; link: string | null; linkTitle: string | null }[]
  review: ReviewItem[]
  backupDir: string | null
}

const queryOf = ({ withoutSshKeys, withoutS3, withoutNotifications }: ExportOptions) =>
  `?withoutSshKeys=${withoutSshKeys}&withoutS3=${withoutS3}&withoutNotifications=${withoutNotifications}`

export function useExportSummary(options: ExportOptions) {
  return useQuery({
    queryKey: ['config', 'export', options],
    queryFn: () => api.get<ExportSummary>(`/transfer/export${queryOf(options)}`),
    gcTime: 0,
  })
}

export const writeExport = (request: { folder: string; fileName: string; overwrite: boolean } & ExportOptions) =>
  api.post<{ path: string; summary: ExportSummary }>('/transfer/export', request)

/** The content of the file, character for character. */
export const exportText = async (options: ExportOptions) => (await api.post<{ json: string }>(`/transfer/export/text${queryOf(options)}`)).json

/** Hands the file to the browser, which puts it where its downloads go. */
export async function downloadExport(fileName: string, options: ExportOptions) {
  const url = URL.createObjectURL(new Blob([await exportText(options)], { type: 'application/json' }))
  const link = document.createElement('a')
  link.href = url
  link.download = fileName.endsWith('.json') ? fileName : `${fileName}.json`
  link.click()
  URL.revokeObjectURL(url)
}

export const previewImport = (request: ImportRequest) => api.post<ImportPreview>('/transfer/import/preview', request)

export function useImport() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (request: ImportRequest) => api.post<ImportResult>('/transfer/import', request),
    // Everything on every page comes from what was just replaced; also after a failure, for some steps are done then.
    onSettled: () => client.invalidateQueries(),
  })
}
