import { Anchor, Badge, Button, Group, Tabs, Text } from '@mantine/core'
import { useQueryClient } from '@tanstack/react-query'
import { Link, useParams, useSearchParams } from 'react-router-dom'
import { EmptyState } from '../../../components/EmptyState'
import { EnvironmentTag } from '../../../components/EnvironmentTag'
import { isProduction } from '../../../components/environments'
import { ErrorNote } from '../../../components/ErrorNote'
import { Page } from '../../../components/Page'
import { useTargets } from '../api'
import { useObjects, useViewerServer, type RoutineKind } from './api'
import { DataTab } from './DataTab'
import { ObjectList, type Selection } from './ObjectList'
import { SqlTab } from './SqlTab'
import { RoutineView, StructureTab } from './StructureTab'
import './viewer.css'

/** The read-only database viewer. What is open is in the URL, so other pages can link to it. */
export function ViewerPage({ base }: { base: string }) {
  const { target: name = '' } = useParams()
  const [params, setParams] = useSearchParams()
  const targets = useTargets()
  const client = useQueryClient()
  const target = targets.data?.find((item) => item.name === name)
  const server = useViewerServer(target ? name : null)
  const database = params.get('database') ?? target?.database ?? ''
  const objects = useObjects(server.data ? name : null, database)

  const tableName = params.get('table')
  const table = objects.data?.tables.find((item) => item.name === tableName)
  const routine = params.get('routine')
  const kind = params.get('kind') as RoutineKind | null
  const tab = params.get('tab') ?? 'data'
  const selected: Selection | undefined = tableName ? { table: tableName } : routine && kind ? { routine, kind } : undefined
  const show = (next: Record<string, string>) => setParams({ database, ...next })

  const title = (
    <Group gap="xs">
      <Anchor component={Link} to={base} inherit>
        Databases
      </Anchor>
      {name}
      {target && <EnvironmentTag name={target.environment} />}
      <Badge color="teal" variant="outline" tt="none" title="The server itself refuses changes in these sessions, and only reading statements are sent">
        read-only
      </Badge>
      {server.data && (
        <Text c="dimmed" fz="xs" fw={400}>
          {target?.where} · MySQL {server.data.version} · {server.data.user}
        </Text>
      )}
    </Group>
  )

  return (
    <Page
      fill
      title={title}
      actions={
        <>
          <Button variant="default" component={Link} to={`${base}/compare?${new URLSearchParams({ left: name, leftDatabase: database })}`}>
            Compare…
          </Button>
          <Button variant="default" loading={objects.isFetching} onClick={() => client.invalidateQueries({ queryKey: ['mysql', 'viewer', name] })}>
            Refresh
          </Button>
        </>
      }
    >
      <ErrorNote error={targets.error ?? server.error} />
      {targets.data && !target && <EmptyState title={`There is no target ${name}`}>It may have been renamed or removed.</EmptyState>}
      {server.isLoading && (
        <Text c="dimmed" fz="sm">
          Connecting…
        </Text>
      )}
      {server.data && target && (
        <div className={isProduction(target.environment) ? 'viewer production' : 'viewer'}>
          <ObjectList
            server={server.data}
            database={database}
            objects={objects.data}
            isLoading={objects.isLoading}
            error={objects.error}
            selected={tab === 'sql' ? undefined : selected}
            onDatabase={(next) => setParams(tab === 'sql' ? { database: next, tab } : { database: next })}
            onSelect={(next) => show('table' in next ? { table: next.table, tab: tab === 'sql' ? 'data' : tab } : { routine: next.routine, kind: next.kind })}
          />
          <Tabs className="viewer-main" keepMounted={false} value={tab === 'sql' ? 'sql' : routine ? 'definition' : tab} onChange={(next) => next && show({ ...(tableName && { table: tableName }), tab: next })}>
            <Tabs.List>
              {routine && tab !== 'sql' ? (
                <Tabs.Tab value="definition">Definition</Tabs.Tab>
              ) : (
                <>
                  <Tabs.Tab value="data">Data</Tabs.Tab>
                  <Tabs.Tab value="structure">Structure</Tabs.Tab>
                </>
              )}
              <Tabs.Tab value="sql">SQL</Tabs.Tab>
              {tab !== 'sql' && (tableName ?? routine) && (
                <Text ml="auto" fw={600} fz="sm" style={{ alignSelf: 'center' }}>
                  {tableName ?? routine}
                </Text>
              )}
            </Tabs.List>
            <Tabs.Panel value="sql" className="viewer-panel">
              <SqlTab key={name} target={name} database={database} server={server.data} />
            </Tabs.Panel>
            <Tabs.Panel value="definition" className="viewer-panel">
              {routine && kind && <RoutineView target={name} database={database} kind={kind} name={routine} />}
            </Tabs.Panel>
            <Tabs.Panel value="data" className="viewer-panel">
              {table ? (
                <DataTab key={`${database}/${table.name}`} target={name} database={database} table={table} pageSize={server.data.pageSize} />
              ) : (
                <NoTable name={objects.data && tableName} />
              )}
            </Tabs.Panel>
            <Tabs.Panel value="structure" className="viewer-panel">
              {table ? <StructureTab target={name} database={database} table={table.name} /> : <NoTable name={objects.data && tableName} />}
            </Tabs.Panel>
          </Tabs>
        </div>
      )}
    </Page>
  )
}

function NoTable({ name }: { name: string | null | undefined }) {
  return name ? <EmptyState title={`There is no table ${name}`} /> : <EmptyState title="No table chosen">Pick one on the left, or write a query on the SQL tab.</EmptyState>
}
