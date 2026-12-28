import { ActionIcon, Badge, Button, Group, Menu, Text, TextInput } from '@mantine/core'
import { useState, type KeyboardEvent } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { useProjectChange } from '../../api/projects'
import type { AppConfig, ScriptConfig } from '../../api/types'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { EmptyState } from '../../components/EmptyState'
import { ErrorNote } from '../../components/ErrorNote'
import { MoveButtons } from '../../components/MoveButtons'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { SortableList } from '../../components/SortableList'
import { hostLabel, scriptHostOf } from '../remote-sessions/api'
import { categoriesOf, freeId, moveScript, toOrder, type Category } from './order'

interface ScriptListEditorProps {
  config: AppConfig
  project: string | null
  scripts: ScriptConfig[]
  base: string
}

/** The list as a thing to change: order, categories, copies, removal. Every change is saved at once. */
export function ScriptListEditor({ config, project, scripts, base }: ScriptListEditorProps) {
  const navigate = useNavigate()
  const change = useProjectChange()
  const [removing, setRemoving] = useState<ScriptConfig>()
  // A category is no more than what its scripts say, so an empty one exists only here.
  const [empty, setEmpty] = useState<string[]>([])
  const [arranged, setArranged] = useState<Category[]>()
  const stored = categoriesOf(scripts)
  // Until the answer is there, what the user has just done.
  const categories = change.isPending && arranged ? arranged : [...stored, ...empty.filter((name) => stored.every((category) => category.name !== name)).map((name) => ({ name, scripts: [] }))]
  const names = categories.map(({ name }) => name)

  function arrange(next: Category[]) {
    setArranged(next)
    // One that has just lost its last script stays, so that something else can be put there.
    setEmpty(next.map(({ name }) => name))
    change.mutate({ project, place: ['scripts'], do: 'sort', ...toOrder(next) })
  }

  function rename(from: string, to: string) {
    if (!to || to === from) return
    // The name of another one: both become one.
    const target = categories.find(({ name }) => name === to)
    const moved = categories.find(({ name }) => name === from)!.scripts
    const next = target
      ? categories.filter(({ name }) => name !== from).map((category) => (category === target ? { name: to, scripts: [...category.scripts, ...moved] } : category))
      : categories.map((category) => (category.name === from ? { name: to, scripts: moved } : category))
    if (moved.length > 0) arrange(next)
    else setEmpty(next.map(({ name }) => name))
  }

  async function duplicate(script: ScriptConfig) {
    const id = freeId(`${script.id}-copy`, scripts.map((item) => item.id))
    await change.mutateAsync({ project, place: ['scripts', script.id], do: 'duplicate', form: { id, name: `${script.name} (copy)` } })
    navigate(`${base}/${id}/edit`)
  }

  return (
    <Page
      title="Edit scripts"
      actions={
        <>
          <Button variant="default" onClick={() => setEmpty([...names, freeId('New category', names, ' ')])}>
            Add a category
          </Button>
          <Button component={Link} to={`${base}/-new`} variant="default">
            New script
          </Button>
          <Button component={Link} to={base}>
            Done
          </Button>
        </>
      }
    >
      <Text c="dimmed" fz="sm">
        Drag a script by its handle, also into another category. Every change is saved at once.
      </Text>
      <ErrorNote error={removing ? undefined : change.error} />
      {categories.length === 0 && <EmptyState title="No scripts yet">Add the first one with “New script”.</EmptyState>}
      {categories.map(({ name, scripts: inside }, position) => (
        <Panel
          key={name}
          flush
          title={<CategoryName name={name} onRename={(to) => rename(name, to)} />}
          actions={
            <>
              {inside.length === 0 && (
                <Button variant="subtle" color="gray" onClick={() => setEmpty(names.filter((other) => other !== name))}>
                  Remove
                </Button>
              )}
              <MoveButtons keys={names} item={name} disabled={change.isPending} onSort={(sorted) => arrange(sorted.map((key) => categories.find((category) => category.name === key)!))} />
            </>
          }
        >
          <SortableList
            scope="scripts"
            items={inside}
            keyOf={({ id }) => id}
            nameOf={(script) => script.name}
            onMove={(id, index) => arrange(moveScript(categories, id, name, index))}
            onLeave={(id, direction) => {
              const next = categories[position + direction]
              if (next) arrange(moveScript(categories, id, next.name, direction < 0 ? next.scripts.length : 0))
            }}
            empty={
              <Text c="dimmed" fz="sm" p="sm">
                Empty: drag a script here, or remove it.
              </Text>
            }
          >
            {(script, handle) => {
              const host = scriptHostOf(config, project, script)
              return (
                <Group gap="xs" wrap="nowrap" className="script-row">
                  {handle}
                  <div style={{ flex: 1, minWidth: 0 }}>
                    <Text fz="sm" truncate>
                      {script.name}
                    </Text>
                    <Text fz="xs" c="dimmed" truncate>
                      {script.description || script.path}
                    </Text>
                  </div>
                  {host && <Badge color="grape" tt="none">{hostLabel(host)}</Badge>}
                  {script.runner === 'screen' && <Badge color="gray" tt="none">screen</Badge>}
                  <Button component={Link} to={`${base}/${script.id}/edit`} size="compact-xs" variant="default">
                    Edit
                  </Button>
                  <Menu position="bottom-end" withinPortal>
                    <Menu.Target>
                      <ActionIcon aria-label={`More for ${script.name}`}>⋯</ActionIcon>
                    </Menu.Target>
                    <Menu.Dropdown>
                      <Menu.Item onClick={() => void duplicate(script).catch(() => undefined)}>Duplicate</Menu.Item>
                      {names.length > 1 && <Menu.Label>Move to</Menu.Label>}
                      {categories.filter((category) => category.name !== name).map((category) => (
                        <Menu.Item key={category.name} onClick={() => arrange(moveScript(categories, script.id, category.name, category.scripts.length))}>
                          {category.name}
                        </Menu.Item>
                      ))}
                      <Menu.Divider />
                      <Menu.Item color="red" onClick={() => setRemoving(script)}>
                        Remove
                      </Menu.Item>
                    </Menu.Dropdown>
                  </Menu>
                </Group>
              )
            }}
          </SortableList>
        </Panel>
      ))}
      <ConfirmDialog
        opened={!!removing}
        title={`Remove "${removing?.name}"?`}
        confirmLabel="Remove"
        danger
        onConfirm={() => change.mutateAsync({ project, place: ['scripts', removing!.id], do: 'remove' })}
        onClose={() => {
          setRemoving(undefined)
          change.reset()
        }}
      >
        It goes from this list. The script file and earlier runs stay.
      </ConfirmDialog>
    </Page>
  )
}

/** Renamed when the field is left. */
function CategoryName({ name, onRename }: { name: string; onRename: (name: string) => void }) {
  const [text, setText] = useState(name)
  const press = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'Enter') event.currentTarget.blur()
    if (event.key === 'Escape') setText(name)
  }
  return (
    <TextInput
      aria-label={`Name of the category ${name}`}
      w={240}
      value={text}
      onChange={(event) => setText(event.currentTarget.value)}
      onKeyDown={press}
      onBlur={() => (text.trim() ? onRename(text.trim()) : setText(name))}
      autoComplete="off"
    />
  )
}
