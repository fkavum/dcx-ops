import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../../api/client'
import { useConfig } from '../../api/hooks'
import type { NotifyConfig } from '../../api/types'

// Twin of Features/Notifications/Status/StatusNotifyContracts.cs

/** An item of the status pages that can send messages; programs of this PC cannot. */
export interface StatusNotifyItem {
  id: string
  /** Null: off. */
  notify: NotifyConfig | null
  /** Null: as "notify". */
  certificateNotify: NotifyConfig | null
  hasCertificate: boolean
  isProduction: boolean
  /** Since when it is down, when that was told or shown as muted. */
  downSince: string | null
  /** It has not worked since the app knows it, so nothing is told before it has worked once. */
  neverWorked: boolean
}

export interface StatusNotifyState {
  /** This PC has no network: what fails elsewhere is not counted. */
  offlineSince: string | null
  items: StatusNotifyItem[]
}

export interface StatusNotifyRequest {
  ids: string[]
  /** Only switches; the chosen channels stay. */
  enabled?: boolean
  /** Without "enabled": what is stored. */
  notify?: NotifyConfig | null
  part?: 'status' | 'certificate'
}

export const isOn = ({ notify, certificateNotify }: StatusNotifyItem) => !!notify?.enabled || !!certificateNotify?.enabled

const key = ['status', 'notify']

export const useStatusNotify = () => useQuery({ queryKey: key, queryFn: () => api.get<StatusNotifyState>('/status/notify'), refetchInterval: 15_000 })

export function useSetStatusNotify() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (request: StatusNotifyRequest) => api.put<StatusNotifyState>('/status/notify', request),
    onSuccess: async (state) => {
      await client.cancelQueries({ queryKey: key })
      client.setQueryData(key, state)
      void client.invalidateQueries({ queryKey: ['config'] })
    },
  })
}

/** Whether a message could reach anybody. */
export const useHasChannel = () => useConfig().data?.config.notifications?.channels.some(({ enabled }) => enabled) ?? false

/** "api" of "endpoint/shop/prod/api", with what tells it from others. */
export function nameOfStatusItem(id: string): string {
  const [kind, first, ...rest] = id.split('/')
  if (kind === 'endpoint') return `${rest.slice(1).join('/')} (${first} ${rest[0]})`
  if (kind === 'service') return `${rest.join('/')} (${first})`
  return id === 's3' ? 'S3' : [first, ...rest].join('/')
}

export const linkToStatusItem = (id: string) => `/general/status?${new URLSearchParams({ item: id })}`
