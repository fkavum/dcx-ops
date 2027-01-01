import type { ScriptArgConfig } from '../../api/types'
import { toId } from '../projects/api'

type ArgType = ScriptArgConfig['type']

export const argTypes: { type: ArgType; title: string; summary: string }[] = [
  { type: 'flag', title: 'Switch', summary: 'On or off: passed when it is on, like --dry-run' },
  { type: 'text', title: 'Text', summary: 'Anything typed: a version, a branch' },
  { type: 'choice', title: 'Choice', summary: 'A dropdown with the values you list, or with a list of the project' },
  { type: 'host', title: 'Host', summary: 'A dropdown with the hosts of General / Hosts / SSH' },
  { type: 'hostLabel', title: 'Label of the host', summary: 'No field in the form: the label that the machine chosen in a Host argument has in General / Hosts / SSH' },
  { type: 'number', title: 'Number', summary: 'Checked, between a minimum and a maximum if you like' },
  { type: 'fixed', title: 'Always passed', summary: 'No field in the form: for --yes and the like' },
  { type: 'secret', title: 'Secret', summary: 'A masked field, given as an environment variable; never shown or stored' },
  { type: 'extra', title: 'Extra arguments', summary: 'A free line, split into several arguments as a shell does' },
]

export const titleOf = (type: ArgType) => argTypes.find((item) => item.type === type)!.title

/** The usual name of a variable: "build password" is BUILD_PASSWORD. */
export const variableFor = (name: string) => toId(name).replaceAll('-', '_').toUpperCase().replace(/^(?=\d)/, '_')

/** The others are not in the form, and get no value. */
export const hasField = (type: ArgType) => type !== 'fixed' && type !== 'hostLabel'
export const takesValue = (type: ArgType) => type !== 'flag' && type !== 'fixed'
export const takesSeveral = (type: ArgType) => type === 'text' || type === 'number' || type === 'choice'

export type FormatKind = 'equals' | 'space' | 'short' | 'alone' | 'long' | 'letter' | 'custom'

const patterns: [FormatKind, RegExp][] = [
  ['equals', /^(--[\w.-]+)=\{value\}$/],
  ['space', /^(--[\w.-]+) \{value\}$/],
  ['short', /^(-\w) \{value\}$/],
  ['alone', /^\{value\}$/],
  ['long', /^(--[\w.-]+)$/],
  ['letter', /^(-\w)$/],
]

export function readFormat(format: string): { kind: FormatKind; option?: string } {
  for (const [kind, pattern] of patterns) {
    const match = pattern.exec(format)
    if (match) return { kind, option: match[1] }
  }
  return { kind: 'custom' }
}

const longOption = (name: string) => `--${toId(name) || 'name'}`

/** The usual ways to write an argument, with its own name. */
export function writeFormat(kind: FormatKind, name: string, current = ''): string {
  const { option } = readFormat(current)
  const long = option?.startsWith('--') ? option : longOption(name)
  const letter = option && !option.startsWith('--') ? option : `-${long[2]}`
  switch (kind) {
    case 'equals':
      return `${long}={value}`
    case 'space':
      return `${long} {value}`
    case 'short':
      return `${letter} {value}`
    case 'alone':
      return '{value}'
    case 'long':
      return long
    case 'letter':
      return letter
    default:
      return current
  }
}

export const formatKinds = (type: ArgType): FormatKind[] => (takesValue(type) ? ['equals', 'space', 'short', 'alone'] : ['long', 'letter'])

/** The same argument as another type: --only={value} becomes --only and back. */
export function formatFor(type: ArgType, name: string, format: string): string {
  if (type === 'secret') return '{value}'
  const { kind } = readFormat(format)
  if (kind !== 'custom' && formatKinds(type).includes(kind)) return format
  if (kind === 'custom' && format.includes('{value}') === takesValue(type)) return format
  if (type === 'extra') return '{value}'
  return writeFormat(takesValue(type) ? (kind === 'letter' ? 'short' : 'equals') : kind === 'short' ? 'letter' : 'long', name, format)
}

/** As long as the format is the usual one for the name, it follows a new name. */
export function followName(format: string, before: string, after: string): string {
  const { kind, option } = readFormat(format)
  return option && option === longOption(before) ? writeFormat(kind, after) : format
}
