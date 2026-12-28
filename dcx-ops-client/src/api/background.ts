import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from './client'
import type { ScheduleConfig } from './types'

// Twins of Core/Scheduling/IBackgroundScheduler.cs and Features/Background/BackgroundController.cs

export interface TaskRun {
  startedAt: string
  endedAt: string
  result: 'succeeded' | 'failed' | 'timedOut' | 'interrupted'
  message: string | null
}

export interface BackgroundTask {
  id: string
  title: string
  description: string | null
  project: string | null
  /** Where it is set up. */
  page: string | null
  schedule: ScheduleConfig
  scheduleText: string
  enabled: boolean
  /** Null: not running. */
  runningSince: string | null
  /** Null: off. */
  nextRun: string | null
  /** Null: never. */
  lastRun: TaskRun | null
}

const key = ['background']

/** Everything the app does by itself. `isOff`: nothing at all, in this instance. */
export function useBackgroundTasks() {
  return useQuery({
    queryKey: key,
    queryFn: () => api.get<{ isOff: boolean; tasks: BackgroundTask[] }>('/background'),
    refetchInterval: ({ state }) => (state.data?.tasks.some(({ runningSince }) => runningSince) ? 1000 : 5000),
  })
}

export function useTaskChanges() {
  const client = useQueryClient()
  const onSettled = () => client.invalidateQueries({ queryKey: key })
  return {
    run: useMutation({ mutationFn: (id: string) => api.post<BackgroundTask>('/background/run', { id }), onSettled }),
    setEnabled: useMutation({ mutationFn: (request: { id: string; enabled: boolean }) => api.put<BackgroundTask>('/background/enabled', request), onSettled }),
  }
}

/** A schedule in words, with its next times; or what is wrong with it. */
export function useSchedulePreview(schedule: ScheduleConfig) {
  return useQuery({
    queryKey: [...key, 'preview', schedule],
    queryFn: () => api.post<{ problem: string | null; text: string; next: string[] }>('/background/preview', schedule),
    placeholderData: (before) => before,
    refetchInterval: 30_000,
  })
}
