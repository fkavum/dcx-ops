import { Alert, Button, Group, Loader, Modal, Stack, Text } from '@mantine/core'
import { useState, type ReactNode } from 'react'
import { useCheckHost } from '../status/api'
import { ErrorNote } from '../../components/ErrorNote'
import { GitSteps, ManualSteps } from './InstallDialog'
import { ResultNote } from './ResultNote'
import { TrustQuestion } from './TrustQuestion'
import { installKey, scanHost, testHost, type HostScan, type SshHostStatus, type SshResult } from './api'

interface SetupDialogProps {
  host: SshHostStatus | undefined
  /** Of the key the host uses. */
  publicKey: string
  onClose: () => void
}

/** Trust, install the key, test: one after the other, and it stops where it needs an answer. */
export function SetupDialog({ host, publicKey, onClose }: SetupDialogProps) {
  return (
    <Modal opened={!!host} onClose={onClose} title={`Set up ${host?.name}`} size="lg" centered>
      {host && <Steps key={host.name} host={host} publicKey={publicKey} onClose={onClose} />}
    </Modal>
  )
}

type Step = 'trust' | 'install' | 'test'
const steps: Step[] = ['trust', 'install', 'test']

type Stage =
  | { at: 'start' }
  | { at: Step; state: 'busy' }
  /** The question is on screen. */
  | { at: 'trust'; state: 'asks'; scan: HostScan }
  /** The app could not do it; a git server never lets it. */
  | { at: 'install'; state: 'asks'; result?: SshResult }
  | { at: Step; state: 'failed'; error?: Error; result?: SshResult }
  | { at: 'done'; result: SshResult }

function Steps({ host, publicKey, onClose }: SetupDialogProps & { host: SshHostStatus }) {
  const [stage, setStage] = useState<Stage>({ at: 'start' })
  const [notes, setNotes] = useState<Partial<Record<Step, string>>>({})
  const checkHost = useCheckHost()
  const note = (step: Step, text: string) => setNotes((current) => ({ ...current, [step]: text }))

  async function run(step: Step, work: () => Promise<void>) {
    setStage({ at: step, state: 'busy' })
    try {
      await work()
    } catch (e) {
      setStage({ at: step, state: 'failed', error: e as Error })
    }
  }

  const trust = () =>
    run('trust', async () => {
      const scan = await scanHost(host.name)
      if (!scan.trusted) return setStage({ at: 'trust', state: 'asks', scan })
      note('trust', 'trusted already')
      await install()
    })

  const install = () =>
    run('install', async () => {
      // It may be there already, and then this PC needs no login of its own.
      const before = await testHost(host.name)
      if (before.ok) {
        note('install', 'installed already')
        return finish(before)
      }
      if (before.problem !== 'keyRefused') return setStage({ at: 'test', state: 'failed', result: before })
      if (host.git) return setStage({ at: 'install', state: 'asks' })
      const result = await installKey(host.name)
      if (!result.ok) return setStage({ at: 'install', state: 'asks', result })
      note('install', 'installed')
      await test()
    })

  const test = () =>
    run('test', async () => {
      const result = await testHost(host.name)
      if (result.ok) finish(result)
      else setStage({ at: 'test', state: 'failed', result })
    })

  function finish(result: SshResult) {
    setStage({ at: 'done', result })
    void checkHost(host.name)
  }

  const titles: Record<Step, string> = {
    trust: 'Trust the server: confirm once that it is the right one',
    install: host.git ? 'Add the app’s public key to your account there' : 'Install the app’s public key, so that the server lets the app in',
    test: 'Test: log in with that key',
  }
  const obstacle = host.problem
    ? `${host.problem}. Correct it with “Edit…” first.`
    : !host.hasKey && 'The app has no ssh key to log in with yet. Close this, use “Add key…” at the top of the page, then come back.'
  const position = stage.at === 'start' ? -1 : stage.at === 'done' ? steps.length : steps.indexOf(stage.at)

  return (
    <Stack gap="sm">
      <ol className="setup-steps">
        {steps.map((step, i) => (
          <li key={step} aria-current={i === position ? 'step' : undefined} data-state={i < position ? 'done' : i === position ? 'now' : 'later'}>
            {titles[step]}
            {i < position && (
              <Text span c="teal" fz="xs">
                {' '}
                ✓ {notes[step] ?? 'done'}
              </Text>
            )}
            {i === position && 'state' in stage && stage.state === 'busy' && <Loader size={12} ml={8} />}
          </li>
        ))}
      </ol>

      {obstacle && (
        <Alert color="orange" py="xs">
          {obstacle}
        </Alert>
      )}
      {stage.at === 'start' && (
        <Actions onClose={onClose}>
          <Button data-autofocus disabled={!!obstacle} onClick={trust}>
            Start
          </Button>
        </Actions>
      )}

      {stage.at === 'trust' && stage.state === 'asks' && (
        <TrustQuestion
          host={host}
          scan={stage.scan}
          onTrusted={() => {
            note('trust', 'trusted')
            void install()
          }}
          onCancel={onClose}
        />
      )}
      {stage.at === 'install' && stage.state === 'asks' && (
        <>
          {host.git ? (
            <GitSteps host={host} publicKey={publicKey} />
          ) : (
            <>
              <Alert color="orange" py="xs">
                {stage.result?.hint ?? 'The key could not be installed.'}
              </Alert>
              <ManualSteps host={host} />
            </>
          )}
          <Actions onClose={onClose}>
            <Button onClick={test}>I have done that: test</Button>
          </Actions>
        </>
      )}
      {'state' in stage && stage.state === 'failed' && (
        <>
          <ErrorNote error={stage.error} />
          {stage.result && <ResultNote result={stage.result} />}
          <Actions onClose={onClose}>
            <Button onClick={trust}>Start again</Button>
          </Actions>
        </>
      )}
      {stage.at === 'done' && (
        <>
          <Alert color="teal" py="xs" role="status">
            {host.name} is set up: the app can log in ({stage.result.milliseconds} ms).
          </Alert>
          <Group justify="flex-end">
            <Button data-autofocus onClick={onClose}>
              Close
            </Button>
          </Group>
        </>
      )}
    </Stack>
  )
}

function Actions({ onClose, children }: { onClose: () => void; children: ReactNode }) {
  return (
    <Group justify="flex-end" gap="xs">
      <Button variant="default" onClick={onClose}>
        Close
      </Button>
      {children}
    </Group>
  )
}
