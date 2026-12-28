import { Button, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { Link, NavLink, Route, Routes, useParams } from 'react-router-dom'
import type { AppConfig, ScriptConfig } from '../../api/types'
import { EmptyState } from '../../components/EmptyState'
import { Page } from '../../components/Page'
import { scriptHostOf } from '../remote-sessions/api'
import { SessionsPanel } from '../remote-sessions/SessionsPanel'
import { groupOf } from './api'
import { ScriptEditor } from './ScriptEditor'
import { ScriptJobs } from './ScriptJobs'
import { ScriptListEditor } from './ScriptListEditor'
import { ScriptRunner } from './ScriptRunner'
import './scripts.css'

interface ScriptsPageProps {
  config: AppConfig
  /** null = the scripts of the General tab. */
  project: string | null
  scripts: ScriptConfig[]
  /** URL of this section. */
  base: string
}

export function ScriptsPage(props: ScriptsPageProps) {
  // An id cannot begin with "-", so these are never a script.
  return (
    <Routes>
      <Route path="-new" element={<ScriptEditor {...props} />} />
      <Route path="-list" element={<ScriptListEditor {...props} />} />
      <Route path=":scriptId/edit" element={<EditedScript {...props} />} />
      <Route path="*" element={<RunPage {...props} />} />
    </Routes>
  )
}

function RunPage(props: ScriptsPageProps) {
  const { scripts, base } = props
  const add = (
    <Button component={Link} to={`${base}/-new`} variant="default">
      New script
    </Button>
  )
  if (scripts.length === 0) {
    return (
      <Page title="Scripts" actions={add}>
        <EmptyState title="No scripts yet">
          A script of yours gets a form here, with a field for each of its options, and runs on this PC or on another machine. Add the first one with “New script”.
        </EmptyState>
      </Page>
    )
  }

  return (
    <Page
      fill
      title="Scripts"
      actions={
        <>
          <Button component={Link} to={`${base}/-list`} variant="default">
            Edit scripts
          </Button>
          {add}
        </>
      }
    >
      <div className="scripts">
        <ScriptList {...props} />
        <div className="scripts-main">
          <Routes>
            <Route index element={<RecentRuns {...props} />} />
            <Route path=":scriptId" element={<SelectedScript {...props} />} />
          </Routes>
        </div>
      </div>
    </Page>
  )
}

function ScriptList({ config, project, scripts, base }: ScriptsPageProps) {
  const hostOf = (script: ScriptConfig) => scriptHostOf(config, project, script)
  const [query, setQuery] = useState('')
  const words = query.toLowerCase().split(/\s+/).filter(Boolean)
  const found = scripts.filter((script) => {
    const text = `${script.name} ${script.id} ${script.description ?? ''} ${groupOf(script)} ${hostOf(script)} ${script.path}`.toLowerCase()
    return words.every((word) => text.includes(word))
  })
  const groups = [...new Set(found.map(groupOf))]

  return (
    <div className="scripts-list">
      <TextInput
        placeholder="Search scripts"
        aria-label="Search scripts"
        value={query}
        onChange={(event) => setQuery(event.currentTarget.value)}
      />
      <nav aria-label="Scripts">
        {found.length === 0 && (
          <Text c="dimmed" fz="sm" p="xs">
            Nothing found.
          </Text>
        )}
        {groups.map((group) => (
          <section key={group}>
            <Text c="dimmed" fz="xs" fw={600} px="xs" pt="sm" pb={2}>
              {group}
            </Text>
            {found
              .filter((script) => groupOf(script) === group)
              .map((script) => (
                <NavLink key={script.id} to={`${base}/${script.id}`} className="scripts-item" title={script.description ?? undefined}>
                  <span>{script.name}</span>
                  {hostOf(script) && <span className="scripts-host">{hostOf(script)}</span>}
                </NavLink>
              ))}
          </section>
        ))}
      </nav>
    </div>
  )
}

function EditedScript(props: ScriptsPageProps) {
  const { scriptId } = useParams()
  const script = props.scripts.find(({ id }) => id === scriptId)
  return script ? (
    <ScriptEditor key={script.id} {...props} script={script} />
  ) : (
    <Page title="Scripts">
      <EmptyState title="No such script">It is not in the config any more.</EmptyState>
    </Page>
  )
}

function SelectedScript({ config, project, scripts, base }: ScriptsPageProps) {
  const { scriptId } = useParams()
  const script = scripts.find(({ id }) => id === scriptId)
  return script ? (
    <ScriptRunner key={script.id} config={config} project={project} script={script} editUrl={`${base}/${script.id}/edit`} />
  ) : (
    <EmptyState title="No such script">It is not in the config any more.</EmptyState>
  )
}

function RecentRuns({ config, project, scripts }: ScriptsPageProps) {
  const hosts = [...new Set(scripts.filter(({ runner }) => runner === 'screen').map((script) => scriptHostOf(config, project, script)))]
  return (
    <>
      <ScriptJobs project={project} title="Recent runs" />
      {hosts.map((host) => (
        <SessionsPanel key={host} config={config} host={host} filter={({ label }) => label.project === project} />
      ))}
    </>
  )
}
