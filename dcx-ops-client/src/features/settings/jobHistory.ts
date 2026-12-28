import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client'

// Twins of Features/Jobs/JobCleanup.cs

export interface JobHistoryLimits {
  days: number
  maxJobs: number
  maxMegabytes: number
}

export interface JobHistory {
  limits: JobHistoryLimits
  jobs: number
  bytes: number
  /** What these limits would remove now. */
  removeJobs: number
  removeBytes: number
  /** Over a limit, but kept all the same. */
  kept: number
}

const key = ['jobs', 'history']

export const useJobHistory = () => useQuery({ queryKey: key, queryFn: () => api.get<JobHistory>('/jobs/history'), staleTime: 0 })

/** With limits that are not saved. */
export const previewJobHistory = (limits: JobHistoryLimits) => api.post<JobHistory>('/jobs/history/preview', limits)

export function useJobHistoryChanges() {
  const client = useQueryClient()
  return {
    save: useMutation({
      mutationFn: (limits: JobHistoryLimits) => api.put<JobHistory>('/jobs/history', limits),
      onSuccess: (history) => {
        client.setQueryData(key, history)
        void client.invalidateQueries({ queryKey: ['config'] })
      },
    }),
    clean: useMutation({
      mutationFn: () => api.post<{ jobs: number; bytes: number }>('/jobs/history/clean'),
      onSettled: () => client.invalidateQueries({ queryKey: ['jobs'] }),
    }),
  }
}
