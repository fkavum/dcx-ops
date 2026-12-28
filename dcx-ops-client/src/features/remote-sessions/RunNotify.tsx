import { ActionIcon } from '@mantine/core'
import { ErrorNote } from '../../components/ErrorNote'
import { BellIcon } from '../status/BellIcon'
import { useSetRunNotify, type RemoteSession } from './api'
import { NotifyEndField } from './NotifyEndField'

/** For the page of a run that is alive. */
export function RunNotifyField({ host, run }: { host: string; run: RemoteSession }) {
  const set = useSetRunNotify(host)
  return (
    <div>
      <NotifyEndField value={run.notify} disabled={set.isPending} onChange={(notify) => set.mutate({ session: run.name, notify })} />
      <ErrorNote error={set.error} />
    </div>
  )
}

const labels = { off: 'Off: click to be told when this run ends', on: 'You are told when this run ends', onFailure: 'You are told when this run fails' }

/** For a line of the list: only on and off. */
export function RunNotifyBell({ host, run }: { host: string; run: RemoteSession }) {
  const set = useSetRunNotify(host)
  return (
    <ActionIcon
      aria-label={`Notify me when ${run.label.title} ends: ${run.notify === 'off' ? 'off' : 'on'}`}
      title={set.error?.message ?? labels[run.notify]}
      color={set.isError ? 'red' : undefined}
      loading={set.isPending}
      onClick={(event) => {
        event.stopPropagation()
        set.mutate({ session: run.name, notify: run.notify === 'off' ? 'on' : 'off' })
      }}
    >
      <BellIcon state={run.notify === 'off' ? 'off' : 'on'} />
    </ActionIcon>
  )
}
