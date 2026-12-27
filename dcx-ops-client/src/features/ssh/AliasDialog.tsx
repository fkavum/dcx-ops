import { Alert, Button, Checkbox, Code, Group, Modal, Stack, Text, TextInput } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { useState, type ReactNode } from 'react'
import { ErrorNote } from '../../components/ErrorNote'
import { useAliasChanges, useAliasPlan, type AliasFileChange, type AliasRequest, type AliasShell, type AliasStatus } from './alias'

interface AliasDialogProps {
  /** Closed when undefined. */
  kind: 'set' | 'remove' | undefined
  status: AliasStatus
  onDone: (kind: 'set' | 'remove') => void
  onClose: () => void
}

/** Shows every line that will be written or removed before it is. */
export function AliasDialog({ kind, status, onDone, onClose }: AliasDialogProps) {
  return (
    <Modal opened={!!kind} onClose={onClose} title={kind === 'remove' ? 'Remove alias' : 'Set alias'} size="xl" centered>
      {kind === 'set' && <SetForm status={status} onDone={onDone} onClose={onClose} />}
      {kind === 'remove' && <RemoveForm onDone={onDone} onClose={onClose} />}
    </Modal>
  )
}

type FormProps = Omit<AliasDialogProps, 'kind' | 'status'>

function SetForm({ status, onDone, onClose }: FormProps & { status: AliasStatus }) {
  const present = status.shells.filter((shell) => shell.state !== 'notSet')
  const suggested = status.shells.filter((shell) => shell.suggested)
  const [name, setName] = useState(status.name)
  const [withCopy, setWithCopy] = useState(status.withCopy)
  const [shells, setShells] = useState<string[]>((present.length > 0 ? present : suggested).map((shell) => shell.id))

  return (
    <PlanForm
      request={{ name: name.trim(), withCopy, shells: shells as AliasShell[] }}
      confirmLabel="Set alias"
      problem={shells.length === 0 ? 'Choose at least one shell.' : undefined}
      nothing="Everything is as it should be already."
      onDone={() => onDone('set')}
      onClose={onClose}
    >
      <TextInput
        data-autofocus
        label="Name"
        description={`Short for ssh -F ${status.configFile}`}
        value={name}
        onChange={(event) => setName(event.currentTarget.value)}
        autoComplete="off"
        spellCheck={false}
      />
      <Checkbox.Group label="Shells" value={shells} onChange={setShells}>
        <Group gap="md" mt={4}>
          {status.shells.map((shell) => (
            <Checkbox key={shell.id} value={shell.id} label={shell.title} />
          ))}
        </Group>
      </Checkbox.Group>
      <Checkbox
        label="The same for scp and sftp"
        description="For the name sshf: scpf and sftpf"
        checked={withCopy}
        onChange={(event) => setWithCopy(event.currentTarget.checked)}
      />
    </PlanForm>
  )
}

function RemoveForm({ onDone, onClose }: FormProps) {
  return (
    <PlanForm
      request={{ name: '', withCopy: false, shells: [] }}
      confirmLabel="Remove alias"
      nothing="There is nothing to remove."
      onDone={() => onDone('remove')}
      onClose={onClose}
    />
  )
}

interface PlanFormProps {
  /** Without shells: remove it. */
  request: AliasRequest
  confirmLabel: string
  problem?: string
  /** Shown when the request changes nothing. */
  nothing: string
  children?: ReactNode
  onDone: () => void
  onClose: () => void
}

function PlanForm({ request, confirmLabel, problem, nothing, children, onDone, onClose }: PlanFormProps) {
  const [asked] = useDebouncedValue(request, 250)
  const plan = useAliasPlan(asked)
  const { setAlias, removeAlias } = useAliasChanges()
  const remove = confirmLabel === 'Remove alias'
  const run = remove ? removeAlias : setAlias
  // Only what is on the screen may be confirmed.
  const shown = !plan.isFetching && !plan.error && JSON.stringify(asked) === JSON.stringify(request)
  const ready = shown && !problem && plan.data!.problems.length === 0 && plan.data!.changes.length > 0

  function confirm() {
    const done = {
      onSuccess: () => {
        onDone()
        onClose()
      },
    }
    if (remove) removeAlias.mutate(undefined, done)
    else setAlias.mutate(request, done)
  }

  return (
    <form
      onSubmit={(event) => {
        event.preventDefault()
        if (ready && !run.isPending) confirm()
      }}
    >
      <Stack gap="sm">
        {children}
        {problem ? (
          <Text fz="sm" c="orange">
            {problem}
          </Text>
        ) : (
          <>
            <ErrorNote error={plan.error} />
            {plan.data && plan.data.problems.length > 0 && (
              <Alert color="orange" py="xs" role="alert" title="Not possible like this; nothing is changed">
                {plan.data.problems.map((text) => (
                  <Text key={text} fz="sm" style={{ wordBreak: 'break-word' }}>
                    {text}
                  </Text>
                ))}
              </Alert>
            )}
            {plan.data?.problems.length === 0 && plan.data.changes.length === 0 && <Text fz="sm">{nothing}</Text>}
            {plan.data?.problems.length === 0 && plan.data.changes.map((change) => <Change key={change.path} change={change} />)}
            {plan.data?.problems.length === 0 && plan.data.changes.some((change) => change.action === 'addBlock') && (
              <Text fz="xs" c="dimmed" style={{ wordBreak: 'break-word' }}>
                Before its first change a file is copied to {plan.data.backupDir}. Everything else in it stays as it is.
              </Text>
            )}
          </>
        )}
        <ErrorNote error={run.error} />
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" color={remove ? 'red' : undefined} disabled={!ready} loading={run.isPending}>
            {confirmLabel}
          </Button>
        </Group>
      </Stack>
    </form>
  )
}

const actions = {
  createFile: 'New file',
  addBlock: 'Added at the end of',
  replaceBlock: 'Replaced in',
  removeBlock: 'Removed from',
  deleteFile: 'Deleted, because DCX Ops made it and nothing else is in it:',
}

function Change({ change }: { change: AliasFileChange }) {
  const block = { whiteSpace: 'pre-wrap', wordBreak: 'break-all' } as const
  return (
    <Stack gap={4}>
      <Text fz="sm" style={{ wordBreak: 'break-all' }}>
        {actions[change.action]} <b>{change.path}</b>
        {change.linkTarget && ` (a link to ${change.linkTarget}, which is the file that changes)`}
      </Text>
      {change.oldText !== null && (
        <Code block style={{ ...block, textDecoration: 'line-through' }} c="dimmed">
          {change.oldText}
        </Code>
      )}
      <Code block style={block}>
        {change.text}
      </Code>
    </Stack>
  )
}
