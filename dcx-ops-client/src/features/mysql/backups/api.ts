import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef } from 'react'
import { api } from '../../../api/client'
import type { BackupConfig } from '../../../api/types'

// Twin of Features/Mysql/Backups/BackupContracts.cs; the fields are explained there.

export interface BackupPart {
  database: string
  file: string | null
  size: number
  tables: number
  seconds: number
  jobId: string | null
  error: string | null
}

export interface BackupRun {
  startedAt: string
  endedAt: string
  result: 'succeeded' | 'failed' | 'skipped'
  message: string
  parts: BackupPart[]
  removed: number
  cleanupProblem: string | null
  size: number
}

export interface BackupInfo {
  target: string
  /** Null: no schedule. */
  backup: BackupConfig | null
  scheduleText: string
  rules: string
  nextRun: string | null
  runningSince: string | null
  last: BackupRun | null
  lastGood: BackupRun | null
  skips: number
  isOverdue: boolean
  overdueAt: string | null
}

export interface BackupOverview {
  /** Nothing runs by itself in this instance. */
  isOff: boolean
  targets: BackupInfo[]
}

export interface StoredDump {
  file: string
  place: 'local' | 's3'
  size: number
  takenAt: string
}

export interface BackupPreview {
  problem: string | null
  rules: string
  overdueText: string
  count: number
  now: StoredDump[]
  next: StoredDump[]
  nextRun: string | null
  bucketProblem: string | null
}

export interface BackupFileMarks {
  scheduled: string[]
  next: StoredDump[]
  bucketProblem: string | null
}

const key = ['mysql', 'backups']
const seg = encodeURIComponent

/** All targets. When a run has ended, the list of dumps is read again. */
export function useBackups() {
  const client = useQueryClient()
  const query = useQuery({
    queryKey: key,
    queryFn: () => api.get<BackupOverview>('/mysql/backups'),
    refetchInterval: ({ state }) => (state.data?.targets.some(({ runningSince }) => runningSince) ? 1000 : 10_000),
  })
  const runs = query.data?.targets.map(({ last }) => last?.endedAt).join()
  const seen = useRef(runs)
  useEffect(() => {
    if (runs === undefined) return
    if (seen.current !== undefined && seen.current !== runs) void client.invalidateQueries({ queryKey: ['mysql', 'dumps'] })
    seen.current = runs
  }, [client, runs])
  return query
}

/** What the rules mean for the files that are there. The form need not be saved. */
export const useBackupPreview = (target: string, backup: BackupConfig) =>
  useQuery({
    queryKey: ['mysql', 'dumps', 'preview', target, backup],
    queryFn: ({ signal }) => api.post<BackupPreview>('/mysql/backups/preview', { target, backup }, signal),
    placeholderData: (before) => before,
  })

/** Which dumps a schedule made, and which ones go with the next run. */
export const useBackupMarks = () => useQuery({ queryKey: ['mysql', 'dumps', 'marks'], queryFn: () => api.get<BackupFileMarks>('/mysql/backups/files') })

export function useBackupChanges() {
  const client = useQueryClient()
  const onSuccess = (overview: BackupOverview) => {
    client.setQueryData(key, overview)
    return Promise.all([['config'], ['background'], ['mysql', 'dumps', 'marks'], ['jobs']].map((queryKey) => client.invalidateQueries({ queryKey })))
  }
  return {
    save: useMutation({ mutationFn: ({ target, backup }: { target: string; backup: BackupConfig }) => api.put<BackupOverview>(`/mysql/backups/${seg(target)}`, backup), onSuccess }),
    remove: useMutation({ mutationFn: (target: string) => api.delete<BackupOverview>(`/mysql/backups/${seg(target)}`), onSuccess }),
    run: useMutation({ mutationFn: (target: string) => api.post<BackupOverview>(`/mysql/backups/${seg(target)}/run`, {}), onSuccess }),
  }
}
