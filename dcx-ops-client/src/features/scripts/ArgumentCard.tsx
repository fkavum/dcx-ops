import { ActionIcon, Badge, Button, Checkbox, Code, Group, Input, Menu, Select, SimpleGrid, Stack, Text, TextInput, UnstyledButton } from '@mantine/core'
import { useState, type ReactNode } from 'react'
import type { ChoiceListConfig, HostKind } from '../../api/types'
import { withLists, type ArgumentPreview } from './api'
import { ArgField } from './ArgField'
import { ChoicesField } from './ChoicesField'
import { toScript, type ArgDraft, type ScriptDraft } from './draft'
import { argTypes, followName, formatFor, formatKinds, hasField, readFormat, takesSeveral, takesValue, titleOf, variableFor, writeFormat, type FormatKind } from './formats'

interface ArgumentCardProps {
  script: ScriptDraft
  /** Of the project; General has none. */
  lists: Record<string, ChoiceListConfig>
  index: number
  preview?: ArgumentPreview
  handle: ReactNode
  opened: boolean
  onToggle: () => void
  onChange: (part: Partial<ArgDraft>) => void
  onDuplicate: () => void
  onRemove: () => void
  /** Of a field of this argument; without one, of any. */
  errorOf: (field?: string) => string | undefined
}

/** One argument: a line that says what it does to the command, and below it everything about it. */
export function ArgumentCard({ script, lists, index, preview, handle, opened, onToggle, onChange, onDuplicate, onRemove, errorOf }: ArgumentCardProps) {
  const arg = script.args[index]
  const problem = errorOf()
  return (
    <div className="argument-card">
      <div className="argument-bar">
        {handle}
        <UnstyledButton className="argument-toggle" aria-expanded={opened} onClick={onToggle}>
          <Text fw={600} fz="sm" truncate c={arg.name ? undefined : 'dimmed'}>
            {arg.name || 'no name yet'}
          </Text>
          <Badge color="gray" tt="none" style={{ flexShrink: 0 }}>
            {titleOf(arg.type)}
          </Badge>
          {!opened && (problem ? <Text c="red" fz="xs" truncate>{problem}</Text> : <Code className="argument-sample">{preview?.example}</Code>)}
        </UnstyledButton>
        <Menu position="bottom-end" withinPortal>
          <Menu.Target>
            <ActionIcon aria-label={`More for ${arg.name || 'this argument'}`}>⋯</ActionIcon>
          </Menu.Target>
          <Menu.Dropdown>
            <Menu.Item onClick={onDuplicate}>Duplicate</Menu.Item>
            <Menu.Item color="red" onClick={onRemove}>
              Remove
            </Menu.Item>
          </Menu.Dropdown>
        </Menu>
      </div>
      {opened && <ArgumentFields script={script} lists={lists} index={index} preview={preview} onChange={onChange} errorOf={errorOf} />}
    </div>
  )
}

const text = (value: string | null) => ({ value: value ?? '', autoComplete: 'off', spellCheck: false })

function ArgumentFields({ script, lists, index, preview, onChange, errorOf }: Pick<ArgumentCardProps, 'script' | 'lists' | 'index' | 'preview' | 'onChange' | 'errorOf'>) {
  const arg = script.args[index]
  const [showsMore, setShowsMore] = useState(!!arg.label)
  const { kind } = readFormat(arg.format)
  const kinds = formatKinds(arg.type)
  const hasValue = takesValue(arg.type)
  const isSecret = arg.type === 'secret'
  const isLabel = arg.type === 'hostLabel'
  const hostArgs = script.args.filter((other) => other !== arg && other.type === 'host')
  const machine = script.args.find(({ key }) => key === arg.hostKey)

  return (
    <Stack gap="sm" className="argument-body">
      <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="sm">
        <TextInput
          label="Name"
          withAsterisk
          placeholder="e.g. version"
          autoFocus={!arg.name}
          {...text(arg.name)}
          error={errorOf('name')}
          // The option of a stored argument is what the script knows; only that of a new one is made from the name.
          onChange={({ currentTarget: { value: name } }) => onChange({ name, ...(arg.was === undefined ? { format: followName(arg.format, arg.name, name), ...((arg.variable ?? '') === variableFor(arg.name) ? { variable: variableFor(name) } : {}) } : {}) })}
        />
        <Select
          label="Type"
          allowDeselect={false}
          data={argTypes.map(({ type, title }) => ({ value: type, label: title }))}
          renderOption={({ option }) => (
            <div>
              <Text fz="xs">{option.label}</Text>
              <Text fz="xs" c="dimmed">
                {argTypes.find(({ type }) => type === option.value)?.summary}
              </Text>
            </div>
          )}
          value={arg.type}
          onChange={(value) => {
            const type = value as ArgDraft['type']
            onChange({ type, format: formatFor(type, arg.name, arg.format), variable: type === 'secret' ? variableFor(arg.name) : null, default: null, multiple: arg.multiple && takesSeveral(type), hostKey: type === 'hostLabel' ? hostArgs[0]?.key : undefined })
          }}
        />
      </SimpleGrid>

      {arg.type === 'choice' && (arg.list || Object.keys(lists).length > 0) && (
        <Select
          label="Choices from"
          description={arg.list ? (lists[arg.list]?.choices.join(', ') ?? undefined) : 'A list is shared by all scripts of the project; it is changed in the file of the project ("lists")'}
          allowDeselect={false}
          data={[
            { value: '', label: 'Its own, entered here' },
            ...Object.entries(lists).map(([id, { label }]) => ({ value: id, label: label ? `The list “${label}” (${id})` : `The list ${id}` })),
            // Taken out of the file by hand: still shown, so that it can be exchanged.
            ...(arg.list && !lists[arg.list] ? [{ value: arg.list, label: `${arg.list} (not there)` }] : []),
          ]}
          value={arg.list ?? ''}
          error={errorOf('list')}
          onChange={(list) => onChange({ list: list || null, default: null })}
        />
      )}

      {arg.type === 'choice' && !arg.list && (
        <ChoicesField
          id={`choices of ${arg.key}`}
          choices={arg.choices}
          onChange={(choices) => onChange({ choices })}
          error={errorOf('choices')}
          errorOf={(choice) => errorOf(`choices[${choice}]`)}
        />
      )}

      {arg.type === 'host' && (
        <Select
          label="Hosts to choose from"
          description="The list is that of General / Hosts / SSH, without git servers"
          allowDeselect={false}
          data={[
            { value: '', label: 'This PC and the remote ones' },
            { value: 'remote', label: 'Only remote ones' },
            { value: 'local', label: 'Only this PC' },
          ]}
          value={arg.kinds.length === 1 ? arg.kinds[0] : ''}
          error={errorOf('kinds')}
          onChange={(kind) => onChange({ kinds: kind ? [kind as HostKind] : [], default: null })}
        />
      )}

      {isLabel && (
        <Select
          label="Label of the machine chosen in"
          withAsterisk
          description={hostArgs.length > 0 ? 'Set in General / Hosts / SSH. Without a label there, this argument is left out' : 'Add an argument of the type Host first: the machine is chosen there'}
          allowDeselect={false}
          placeholder="none"
          // One that is gone or of another type now: still shown, so that it can be exchanged.
          data={[
            ...hostArgs.map(({ key, name }) => ({ value: key, label: name || 'no name yet' })),
            ...(machine && !hostArgs.includes(machine) ? [{ value: machine.key, label: `${machine.name} (not of the type Host)` }] : []),
            ...(!machine && arg.host ? [{ value: arg.host, label: `${arg.host} (not there)` }] : []),
          ]}
          value={machine?.key ?? arg.host}
          error={errorOf('host')}
          onChange={(key) => hostArgs.some((other) => other.key === key) && onChange({ hostKey: key! })}
        />
      )}

      {isSecret ? (
        <>
          <TextInput label="Given as the environment variable" withAsterisk placeholder="e.g. BUILD_PASSWORD" styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)' } }} {...text(arg.variable)} error={errorOf('variable')} onChange={(event) => onChange({ variable: event.currentTarget.value.trim() })} />
          <Text fz="xs" c="dimmed" mt={-6}>
            The script reads <Code>{`$${arg.variable || 'BUILD_PASSWORD'}`}</Code>. The value is not on the command line, not in a file and not in the list of runs, so every run asks for it again.
            Left empty, the variable is not set at all. A script that then asks by itself works both ways: fill it in here, or, for one inside screen, answer with “Send input” below its output.
          </Text>
          <Checkbox
            label="Several lines"
            description="A larger field that also reads a file, e.g. for a private key"
            checked={arg.multiline}
            error={errorOf('multiline')}
            onChange={(event) => onChange({ multiline: event.currentTarget.checked })}
          />
        </>
      ) : (
        <>
          <Input.Wrapper label={hasValue ? 'Written on the command line as' : 'Passes'} size="xs" error={errorOf('format')}>
            <Group gap="xs" wrap="nowrap" mt={4}>
              <Select
                w={190}
                aria-label="Usual formats"
                allowDeselect={false}
                data={[...kinds.map((value) => ({ value, label: writeFormat(value, arg.name, arg.format).replace('{value}', 'value') })), ...(kinds.includes(kind) ? [] : [{ value: 'custom', label: 'something else' }])]}
                value={kinds.includes(kind) ? kind : 'custom'}
                onChange={(value) => onChange({ format: writeFormat(value as FormatKind, arg.name, arg.format) })}
              />
              <TextInput flex={1} aria-label="Format" ff="monospace" {...text(arg.format)} onChange={(event) => onChange({ format: event.currentTarget.value })} />
            </Group>
          </Input.Wrapper>
          <Text fz="xs" c="dimmed" mt={-6}>
            {hasValue && (
              <>
                <Code>{'{value}'}</Code> stands for {isLabel ? 'the label' : 'what is entered'}.{' '}
              </>
            )}
            A space separates two arguments; quotes keep words together.
            {preview?.example && (
              <>
                {' '}
                This produces: <Code data-sample>{preview.example}</Code>
              </>
            )}
          </Text>
        </>
      )}

      {takesSeveral(arg.type) && (
        <Group gap="md" align="flex-end">
          <Checkbox label="Takes several values" checked={arg.multiple} onChange={(event) => onChange({ multiple: event.currentTarget.checked, separator: event.currentTarget.checked ? ',' : null, default: null })} />
          {arg.multiple && (
            <Select
              w={260}
              aria-label="How several values are passed"
              allowDeselect={false}
              data={[
                { value: ',', label: 'as one argument, joined by a comma' },
                { value: '', label: 'the argument again for each value' },
                ...(arg.separator && arg.separator !== ',' ? [{ value: arg.separator, label: `as one argument, joined by ${arg.separator}` }] : []),
              ]}
              value={arg.separator ?? ''}
              onChange={(value) => onChange({ separator: value || null })}
            />
          )}
        </Group>
      )}

      {arg.type === 'number' && (
        <SimpleGrid cols={2} spacing="sm">
          <TextInput label="At least" inputMode="decimal" {...text(arg.min)} error={errorOf('min')} onChange={(event) => onChange({ min: event.currentTarget.value })} />
          <TextInput label="At most" inputMode="decimal" {...text(arg.max)} error={errorOf('max')} onChange={(event) => onChange({ max: event.currentTarget.value })} />
        </SimpleGrid>
      )}

      {hasField(arg.type) && (
        <>
          {!isSecret && (
            <div>
              <ArgField
                // The same input as in the run form, so a default can only be what can be entered there.
                arg={{ ...withLists(toScript(script).args, lists)[index], label: arg.type === 'flag' ? 'On by default' : 'Default', help: null, required: false }}
                value={arg.default ?? ''}
                onChange={(value) => onChange({ default: value })}
              />
              {errorOf('default') && <Input.Error size="xs">{errorOf('default')}</Input.Error>}
            </div>
          )}
          <TextInput label="Help" description="Below the field" {...text(arg.help)} onChange={(event) => onChange({ help: event.currentTarget.value })} />
          <Group gap="md">
            {hasValue && <Checkbox label="Required" checked={arg.required} onChange={(event) => onChange({ required: event.currentTarget.checked })} />}
            {!showsMore && (
              <Button size="compact-xs" variant="subtle" color="gray" onClick={() => setShowsMore(true)}>
                Show another label than the name
              </Button>
            )}
          </Group>
          {showsMore && <TextInput label="Label" description="Shown instead of the name" placeholder={(arg.type === 'choice' && arg.list && lists[arg.list]?.label) || arg.name} {...text(arg.label)} onChange={(event) => onChange({ label: event.currentTarget.value })} />}
        </>
      )}
    </Stack>
  )
}
