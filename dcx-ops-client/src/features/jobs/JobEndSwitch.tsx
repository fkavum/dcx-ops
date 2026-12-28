import { Switch } from '@mantine/core'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client'

interface JobNotice {
  enabled: boolean
}

/** One message when this run ends, with its result and how long it took. For a run that is still going. */
export function JobEndSwitch({ jobId }: { jobId: string }) {
  const client = useQueryClient()
  const key = ['jobs', jobId, 'notify']
  const url = `/jobs/${jobId}/notify`
  const notice = useQuery({ queryKey: key, queryFn: () => api.get<JobNotice>(url) })
  const set = useMutation({ mutationFn: (enabled: boolean) => api.put<JobNotice>(url, { enabled }), onSuccess: (state) => client.setQueryData(key, state) })
  return (
    <Switch
      label="Notify me when it ends"
      title={set.error?.message ?? 'Sent to all notification channels'}
      disabled={!notice.data || set.isPending}
      checked={notice.data?.enabled ?? false}
      onChange={(event) => set.mutate(event.currentTarget.checked)}
    />
  )
}
