import { Alert, Badge, Button, Checkbox, Group, List, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import { DataTable, type Column } from '../../components/DataTable'
import { FolderField } from '../../components/FolderField'
import { formatTime } from '../../components/format'
import { Panel } from '../../components/Panel'
import type { Change, ExportPart, ImportPreview, ImportRequest } from './api'
import { ContentsNote } from './ContentsNote'
import { ReviewList } from './ReviewList'

/** `untouched`: not in the file, so this PC keeps what it has. */
type RowState = Change | 'untouched'

const systems = { macOs: 'macOS', windows: 'Windows', linux: 'Linux' }

const sectionNames: Record<string, string> = {
  projectsRoot: 'Projects root',
  hosts: 'Hosts',
  projects: 'Projects',
  general: 'General scripts',
  mysqlTargets: 'Databases',
  s3: 'S3 storage',
  notifications: 'Notifications',
  statusChecks: 'Status checks',
  jobHistory: 'Job history',
  ssh: 'SSH settings',
  tools: 'Program paths',
}

const partNames: Record<ExportPart, string> = { sshKeys: 'SSH keys', s3: 'S3 storage', notifications: 'Notifications' }

const changes: Record<RowState, { label: string; color: string }> = {
  same: { label: 'the same', color: 'gray' },
  new: { label: 'new', color: 'blue' },
  changed: { label: 'replaced', color: 'orange' },
  removed: { label: 'removed', color: 'red' },
  untouched: { label: 'left out', color: 'gray' },
}

const ChangeBadge = ({ state }: { state: RowState }) => (
  <Badge tt="none" color={changes[state].color}>
    {changes[state].label}
  </Badge>
)

interface Row {
  id: string
  name: string
  state: RowState
  detail: string
}

interface ImportPreviewPanelProps {
  preview: ImportPreview
  request: ImportRequest
  isLooking: boolean
  isApplying: boolean
  onLook: (request: ImportRequest) => void
  onApply: (request: ImportRequest) => void
}

export function ImportPreviewPanel({ preview, request, isLooking, isApplying, onLook, onApply }: ImportPreviewPanelProps) {
  const [root, setRoot] = useState(preview.projectsRoot.value)
  const [sshDir, setSshDir] = useState(preview.sshDir.value)
  const [create, setCreate] = useState(true)
  const [keepOthers, setKeepOthers] = useState(false)
  // What the lists below were made for; other folders need another look first.
  const isCurrent = root.trim() === preview.projectsRoot.value && sshDir.trim() === preview.sshDir.value
  const options: ImportRequest = { ...request, projectsRoot: root, sshDir, createProjectsRoot: create, keepOtherKeys: keepOthers }
  const mustCreate = !preview.projectsRoot.exists

  const isOmitted = (part: ExportPart) => preview.omitted.some(({ name }) => name === part)
  const rows: Row[] = [
    ...preview.sections.filter(({ name }) => !((name === 's3' || name === 'notifications') && isOmitted(name))).map((section) => ({
      id: section.name,
      name: sectionNames[section.name] ?? section.name,
      state: section.state,
      detail: [
        section.state !== 'new' && list('new', section.added),
        section.state === 'new' && section.added.join(', '),
        list('replaced', section.changed),
        list('removed', section.removed),
      ]
        .filter(Boolean)
        .join('; '),
    })),
    ...preview.keys.map((key) => ({
      id: `key/${key.name}`,
      name: `SSH key ${key.name}`,
      state: key.state,
      detail: `${key.type} ${key.fingerprint}${key.isDefault ? ', default' : ''}${key.state === 'changed' ? '. This PC has another key with this name' : ''}`,
    })),
    ...preview.otherKeys.map((name) => ({
      id: `other/${name}`,
      name: `SSH key ${name}`,
      state: keepOthers ? ('same' as const) : ('removed' as const),
      detail: 'Only on this PC',
    })),
    ...preview.omitted.map(({ name, effect }) => ({ id: `omitted/${name}`, name: partNames[name], state: 'untouched' as const, detail: effect })),
    {
      id: 'known',
      name: 'Trusted host keys',
      state: preview.knownHosts,
      detail: `${preview.contents.knownHosts} in the file${isOmitted('sshKeys') ? '. The ones of this PC stay; only hosts it does not know are added' : ''}`,
    },
  ]
  const columns: Column<Row>[] = [
    { key: 'name', title: 'What', width: 200, render: (row) => row.name },
    { key: 'state', title: 'On this PC', width: 100, render: (row) => <ChangeBadge state={row.state} /> },
    { key: 'detail', title: '', render: (row) => <Text fz="xs" style={{ overflowWrap: 'anywhere' }}>{row.detail}</Text> },
  ]

  return (
    <Stack gap="sm">
      <Panel title="2. Folders on this PC" hint={`From ${preview.source.computer}, ${systems[preview.source.os]}, ${formatTime(preview.exportedAt)}`}>
        <Stack gap="sm">
          <ContentsNote summary={preview.contents} />
          <FolderField
            label="Projects root"
            description={`Where the projects are, or will be. On the other PC: ${preview.projectsRoot.exported}`}
            value={root}
            onChange={setRoot}
          />
          {isCurrent && mustCreate && (
            <Checkbox label="This folder does not exist yet: create it" checked={create} onChange={(event) => setCreate(event.currentTarget.checked)} />
          )}
          {!preview.sshDirIsFixed && (
            <FolderField label="Folder for the app's ssh keys" description="Not ~/.ssh" placeholder="~/.dcx-ops/ssh" value={sshDir} onChange={setSshDir} />
          )}
          {!isCurrent && (
            <Group gap="xs">
              <Button variant="default" disabled={!root.trim() || !sshDir.trim()} loading={isLooking} onClick={() => onLook(options)}>
                Check these folders
              </Button>
              <Text fz="xs" c="dimmed">
                Shows below what that changes. Nothing is written yet.
              </Text>
            </Group>
          )}
        </Stack>
      </Panel>

      <Panel title="3. What changes">
        <Stack gap="sm">
          <DataTable columns={columns} rows={rows} rowKey={(row) => row.id} />
          {preview.otherKeys.length > 0 && (
            <Checkbox
              label="Keep the ssh keys that only this PC has"
              checked={keepOthers}
              onChange={(event) => setKeepOthers(event.currentTarget.checked)}
            />
          )}
          <List fz="sm">
            <List.Item>
              {preview.alias
                ? `Terminal alias ${preview.alias}: ${preview.aliasShells.length > 0 ? `set up in ${preview.aliasShells.join(', ')}` : 'no shell found on this PC'}`
                : 'The other PC had no terminal alias'}
            </List.Item>
            <List.Item>
              Repositories under the projects root: {preview.foldersFound.length} found, {preview.foldersMissing.length} missing
              {preview.foldersMissing.length > 0 && '. They can be set up after the import'}
            </List.Item>
            {preview.hasSetup && <List.Item>The present config and ssh folder are copied to a backup first</List.Item>}
          </List>
          {preview.review.length > 0 && (
            <div>
              <Text fz="sm" fw={600} c="orange">
                {preview.review.length} to look at afterwards
              </Text>
              <ReviewList items={preview.review} />
            </div>
          )}
          {preview.problems.length > 0 && (
            <Alert color="red" py="xs" role="alert" title="This cannot be imported yet">
              {preview.problems.map((problem) => (
                <Text key={problem} fz="sm">
                  {problem}
                </Text>
              ))}
            </Alert>
          )}
          <Group gap="xs">
            <Button
              disabled={!isCurrent || isLooking || preview.problems.length > 0 || (mustCreate && !create)}
              loading={isApplying}
              onClick={() => onApply(options)}
            >
              {preview.hasSetup ? 'Replace this setup' : 'Import'}
            </Button>
            {!isCurrent && (
              <Text fz="xs" c="dimmed">
                Check the changed folders first.
              </Text>
            )}
          </Group>
        </Stack>
      </Panel>
    </Stack>
  )
}

const list = (what: string, names: string[]) => names.length > 0 && `${what}: ${names.join(', ')}`
