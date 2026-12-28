import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from './client'
import type { NotificationChannelConfig, StatusRulesConfig } from './types'

// Twins of Features/Notifications/NotificationContracts.cs

export type ChannelType = NotificationChannelConfig['type']

export const channelTypes: Record<ChannelType, string> = { telegram: 'Telegram', discord: 'Discord' }

export interface NotificationDelivery {
  channel: string
  type: ChannelType
  state: 'queued' | 'sent' | 'failed'
  attempts: number
  /** Why it failed, or why it still waits. */
  error: string | null
  sentAt: string | null
}

export interface NotificationEntry {
  id: string
  time: string
  severity: 'problem' | 'recovered' | 'info'
  title: string
  lines: string[]
  project: string | null
  environment: string | null
  item: string | null
  /** Ids of the items of the status pages it is about. */
  statusItems: string[]
  dedupKey: string | null
  page: string | null
  /** Set: nothing was sent. */
  muted: 'all' | 'project' | 'item' | null
  /** Why there is no delivery at all. */
  note: string | null
  /** How often the same came again and was not sent. */
  repeats: number
  deliveries: NotificationDelivery[]
}

/** `until` null: until it is ended by hand. */
export interface Mute {
  until: string | null
}

export interface MuteState {
  /** Null: not everything is muted. */
  all: Mute | null
  projects: Record<string, Mute>
  /** By id of the item on the status pages. */
  items: Record<string, Mute>
}

export interface ChannelRequest {
  /** The stored channel; null for a new one. */
  original: string | null
  form: {
    name: string
    type: ChannelType
    enabled: boolean
    /** Null keeps the stored one. */
    botToken: string | null
    chatId: string | null
    /** Null keeps the stored one. */
    webhookUrl: string | null
  }
}

const sentKey = ['notifications', 'sent']
const mutesKey = ['notifications', 'mutes']

export function useSentNotifications() {
  return useQuery({
    queryKey: sentKey,
    queryFn: () => api.get<NotificationEntry[]>('/notifications/sent'),
    refetchInterval: ({ state }) => (state.data?.some(({ deliveries }) => deliveries.some((delivery) => delivery.state === 'queued')) ? 1000 : 10_000),
  })
}

export function useSendAgain() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (id: string) => api.post<NotificationEntry>(`/notifications/sent/${id}/again`),
    onSettled: () => client.invalidateQueries({ queryKey: sentKey }),
  })
}

export function useMutes() {
  return useQuery({ queryKey: mutesKey, queryFn: () => api.get<MuteState>('/notifications/mutes'), refetchInterval: 15_000 })
}

export function useSetMute() {
  const client = useQueryClient()
  return useMutation({
    /** Without a project and an item: everything. Without minutes: until it is ended. */
    mutationFn: (request: { project?: string; item?: string; muted: boolean; minutes?: number }) => api.put<MuteState>('/notifications/mutes', request),
    onSuccess: (state) => client.setQueryData(mutesKey, state),
  })
}

export function useSaveStatusRules() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: (rules: StatusRulesConfig) => api.put('/notifications/status-rules', rules),
    onSuccess: () => client.invalidateQueries({ queryKey: ['config'] }),
  })
}

export function useChannelChanges() {
  const client = useQueryClient()
  const onSuccess = () => client.invalidateQueries({ queryKey: ['config'] })
  return {
    save: useMutation({ mutationFn: (request: ChannelRequest) => api.put('/notifications/channels', request), onSuccess }),
    remove: useMutation({ mutationFn: (name: string) => api.delete(`/notifications/channels?name=${encodeURIComponent(name)}`), onSuccess }),
    test: useMutation({
      mutationFn: (request: ChannelRequest) => api.post<{ ok: boolean; message: string }>('/notifications/channels/test', request),
      onSettled: () => client.invalidateQueries({ queryKey: sentKey }),
    }),
  }
}
