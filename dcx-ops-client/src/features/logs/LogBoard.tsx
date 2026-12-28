import { Button, Group, Select, Text } from '@mantine/core'
import { useLocalStorage } from '@mantine/hooks'
import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import type { AppConfig, LogAlertConfig, ProjectConfig } from '../../api/types'
import { EmptyState } from '../../components/EmptyState'
import { ErrorNote } from '../../components/ErrorNote'
import { Page } from '../../components/Page'
import { PaneGrid } from '../../components/PaneGrid'
import { Panel } from '../../components/Panel'
import { noMatches, type SearchState } from '../../components/terminal/PaneView'
import { noQuery, type SearchQuery } from '../../components/terminal/pattern'
import { SearchInput } from '../../components/terminal/SearchInput'
import type { PaneHandle } from '../../components/TerminalPane'
import { AlertDialog } from './alerts/AlertDialog'
import { AlertsButton } from './alerts/AlertsButton'
import { useLogGroups } from './api'
import { EnvironmentTag } from '../../components/EnvironmentTag'
import { LogPane } from './LogPane'
import { describe, findSource, refKey, useOpenLogs, type LogRef } from './selection'
import { SourceGroups } from './SourceGroups'

interface LogBoardProps {
  config: AppConfig
  /** Whose sources can be picked right now; panes of other projects stay open. */
  project: ProjectConfig
  /** Name under which the open panes are remembered. */
  scope: string
  projectPicker?: ReactNode
}

/** Pick log sources, see them side by side. */
export function LogBoard({ config, project, scope, projectPicker }: LogBoardProps) {
  const [stored, setOpen] = useOpenLogs(scope)
  const [lines, setLines] = useLocalStorage({ key: 'dcx-ops.logs.lines', defaultValue: '200', getInitialValueInEffect: false })

  const hasSources = project.services.some(({ environments }) => environments.some(({ logSources }) => logSources.length > 0))

  // The config may have changed since.
  const open = stored.filter((ref) => findSource(config, ref))
  const isOpen = (ref: LogRef) => open.some((other) => refKey(other) === refKey(ref))
  const close = (ref: LogRef) => setOpen(open.filter((other) => refKey(other) !== refKey(ref)))
  const groups = useLogGroups()
  const groupsOf = (id: string) => groups.data?.find((entry) => entry.project === id)?.groups ?? []
  const [params, setParams] = useSearchParams()
  // A link to a log, and maybe to a line in it: it is opened next to the others, and the address is forgotten.
  const [link] = useState(() => {
    const [service, environment, source, line] = ['service', 'environment', 'source', 'find'].map((name) => params.get(name))
    return service && environment && source ? { ref: { project: project.id, service, environment, source }, line: line ?? undefined } : undefined
  })
  useEffect(() => {
    if (!link) return
    if (findSource(config, link.ref) && !isOpen(link.ref)) setOpen([...open, link.ref])
    setParams({}, { replace: true })
    // oxlint-disable-next-line react-hooks/exhaustive-deps
  }, [link])
  const [alert, setAlert] = useState<{ project: string; start: Partial<LogAlertConfig> }>()
  const search = useSharedSearch(open.map(refKey))

  const groupOf = (ref: LogRef) => groupsOf(ref.project).find(({ name }) => name.toLowerCase() === ref.environment.toLowerCase())

  return (
    <Page
      fill
      title="Logs"
      actions={
        <>
          {open.length > 1 && <SearchInput query={search.query} onChange={search.setQuery} state={search.state} onStep={search.step} label="Find in all open logs" placeholder={`Find in all ${open.length} logs`} />}
          <Text c="dimmed" fz="xs">
            History
          </Text>
          <Select
            aria-label="Lines of history"
            w={120}
            allowDeselect={false}
            data={['50', '200', '1000', '5000', '20000'].map((value) => ({ value, label: `${value} lines` }))}
            value={lines}
            onChange={(value) => value && setLines(value)}
          />
          <Button variant="default" disabled={open.length === 0} onClick={() => setOpen([])}>
            Close all
          </Button>
          <AlertsButton project={scope === project.id ? project.id : undefined} />
          <Button component={Link} to={`/projects/${project.id}/logs/edit`} variant="default">
            Edit sources
          </Button>
        </>
      }
    >
      <ErrorNote error={groups.error} />
      <div style={{ flexShrink: 0 }}>
        <Panel flush title="Sources" hint="Click to open or close" actions={projectPicker}>
          <SourceGroups
            key={project.id}
            config={config}
            project={project}
            groups={groupsOf(project.id)}
            isOpen={isOpen}
            onOpen={(refs) => setOpen([...open, ...refs])}
            onClose={close}
          />
        </Panel>
      </div>
      {open.length === 0 ? (
        hasSources ? (
          <EmptyState title="No log open">Pick one or more sources above. They stay picked until you close them.</EmptyState>
        ) : (
          <EmptyState title="No log sources yet">
            A log source is the output of a container, or a log file that a service writes, on this PC or on a server. Once it is added, one click follows it live, next to others.
            <Group justify="center" mt="sm">
              <Button component={Link} to={`/projects/${project.id}/logs/edit?add=local`}>
                Add the first log source
              </Button>
            </Group>
          </EmptyState>
        )
      ) : (
        <PaneGrid>
          {open.map((ref) => {
            const { project: owner, place, source } = findSource(config, ref)!
            const group = groupOf(ref)
            return (
              <LogPane
                key={refKey(ref)}
                source={ref}
                lines={Number(lines)}
                title={`${scope === owner.id ? '' : `${owner.name} `}${ref.service} · ${source.name}`}
                tag={group && <EnvironmentTag name={group.name} look={group} />}
                hint={describe(source, place, group?.host)}
                stamped={source.type === 'docker'}
                openAt={link && refKey(link.ref) === refKey(ref) ? link.line : undefined}
                sharedQuery={search.shared}
                onSearch={search.listenerOf(refKey(ref))}
                handle={search.handleOf(refKey(ref))}
                onCreateAlert={({ text, regex, matchCase, wholeWord }: SearchQuery) =>
                  setAlert({
                    project: ref.project,
                    start: {
                      service: ref.service,
                      environment: ref.environment,
                      source: ref.source,
                      // Rules know no "whole words", but the expression for it.
                      pattern: wholeWord ? `\\b(?:${regex ? text : text.replace(/[\\^$.*+?()[\]{}|]/g, '\\$&')})\\b` : text,
                      regex: regex || wholeWord,
                      matchCase,
                    },
                  })
                }
                onClose={() => close(ref)}
              />
            )
          })}
        </PaneGrid>
      )}
      {alert && <AlertDialog config={config} project={alert.project} start={alert.start} onClose={() => setAlert(undefined)} />}
    </Page>
  )
}

/** One search in all panes: each counts for itself, and next and previous walk from one to the other in the order of the page. */
function useSharedSearch(keys: string[]) {
  const [query, setQueryState] = useState(noQuery)
  /** Undefined until it was used, so that the panes keep what was typed in them. */
  const [shared, setShared] = useState<SearchQuery>()
  const [states, setStates] = useState<Record<string, SearchState>>({})
  const [active, setActive] = useState<string>()
  const handles = useRef(new Map<string, PaneHandle>())
  const functions = useRef(new Map<string, { listen: (state: SearchState) => void; handle: (pane: PaneHandle | null) => void }>())

  // The same functions each time, or the panes would let go and take hold again at every drawing.
  const functionsOf = useCallback((key: string) => {
    let known = functions.current.get(key)
    if (!known) {
      known = {
        listen: (state) => setStates((all) => ({ ...all, [key]: state })),
        handle: (pane) => void (pane ? handles.current.set(key, pane) : handles.current.delete(key)),
      }
      functions.current.set(key, known)
    }
    return known
  }, [])

  const found = keys.map((key) => ({ key, state: states[key] ?? noMatches }))
  const before = found.slice(0, Math.max(0, keys.indexOf(active ?? ''))).reduce((sum, { state }) => sum + state.total, 0)
  const current = found.find(({ key }) => key === active)?.state.current ?? 0
  const state: SearchState = {
    error: found.find(({ state: pane }) => pane.error)?.state.error,
    total: found.reduce((sum, { state: pane }) => sum + pane.total, 0),
    capped: found.some(({ state: pane }) => pane.capped),
    current: current > 0 ? before + current : 0,
  }

  return {
    query,
    shared,
    state: query.text ? state : noMatches,
    setQuery(next: SearchQuery) {
      setQueryState(next)
      setShared(next)
      setActive(undefined)
    },
    listenerOf: (key: string) => functionsOf(key).listen,
    handleOf: (key: string) => functionsOf(key).handle,
    step(direction: 1 | -1) {
      const order = found.filter(({ state: pane }) => pane.total > 0).map(({ key }) => key)
      if (order.length === 0) return
      const at = active ? order.indexOf(active) : -1
      if (at >= 0 && handles.current.get(order[at])?.step(direction)) return
      if (at >= 0) handles.current.get(order[at])?.leave()
      const next = order[at < 0 ? (direction > 0 ? 0 : order.length - 1) : (at + direction + order.length) % order.length]
      handles.current.get(next)?.jump(direction > 0 ? 'first' : 'last')
      setActive(next)
    },
  }
}
