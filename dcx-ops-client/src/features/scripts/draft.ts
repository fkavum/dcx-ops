import { changedFields } from '../../api/projectForm'
import type { ScriptArgConfig, ScriptConfig } from '../../api/types'
import { hasField, takesSeveral } from './formats'

// What the editor works on: a script with keys that stay while names are typed, and texts where a number may be unfinished.

export interface ChoiceDraft {
  key: string
  value: string
  label: string
}

export interface ArgDraft extends Omit<ScriptArgConfig, 'choices' | 'choiceLabels' | 'min' | 'max'> {
  key: string
  /** The stored name, so that what refers to the argument follows a new one. */
  was?: string
  /** Of a hostLabel: the key of the argument that "host" names, so that it is still this one while names are typed. Missing: there is none of that name. */
  hostKey?: string
  choices: ChoiceDraft[]
  min: string
  max: string
}

export interface ScriptDraft extends Omit<ScriptConfig, 'args'> {
  args: ArgDraft[]
}

let count = 0
export const newKey = () => `new ${++count}`

const emptyArg: Omit<ScriptArgConfig, 'name'> = {
  label: null, help: null, type: 'text', format: '{value}', required: false, default: null, choices: [], choiceLabels: {}, multiple: false, separator: null, min: null, max: null, variable: null, kinds: [], host: null, list: null, multiline: false,
}

export const emptyScript: ScriptConfig = {
  id: '', name: '', description: null, group: null, service: null, path: '', windowsPath: null, workingDirectory: null, host: null, environment: null,
  runner: 'process', confirm: false, notifyEnd: 'off', args: [], env: {},
}

const toArgDraft = ({ choices, choiceLabels, min, max, ...arg }: ScriptArgConfig, was?: string): ArgDraft => ({
  ...arg,
  key: was === undefined ? newKey() : `stored ${was}`,
  was,
  choices: choices.map((value, index) => ({ key: `${index} ${value}`, value, label: choiceLabels[value] ?? '' })),
  min: min === null ? '' : String(min),
  max: max === null ? '' : String(max),
})

const linkHosts = (args: ArgDraft[]) => args.map((arg) => (arg.type === 'hostLabel' ? { ...arg, hostKey: args.find(({ name }) => name === arg.host)?.key } : arg))

export const newArg = (arg: Partial<ScriptArgConfig>): ArgDraft => toArgDraft({ name: '', ...emptyArg, ...arg })

export const toDraft = (script: ScriptConfig): ScriptDraft => ({ ...script, args: linkHosts(script.args.map((arg) => toArgDraft(arg, arg.name))) })

const toNumber = (text: string) => (text.trim() === '' ? null : Number.isFinite(Number(text)) ? Number(text) : text)

/** As the config has it, without what means nothing for the type. */
function toArg(arg: ArgDraft, _index: number, all: ArgDraft[]) {
  const { key: _, was, hostKey, min, max, ...rest } = arg
  const list = arg.type === 'choice' ? arg.list : null
  // Its own choices stay in the draft, for who goes back to them.
  const choices = arg.type === 'choice' && !list ? arg.choices.map((choice) => ({ value: choice.value.trim(), label: choice.label.trim() })) : []
  const multiple = arg.multiple && takesSeveral(arg.type)
  return {
    ...rest,
    name: arg.name.trim(),
    required: arg.required && arg.type !== 'flag' && hasField(arg.type),
    default: !hasField(arg.type) || arg.type === 'secret' ? null : arg.default,
    format: arg.type === 'secret' ? '{value}' : arg.format,
    variable: arg.type === 'secret' ? arg.variable : null,
    multiline: arg.type === 'secret' && arg.multiline,
    list,
    kinds: arg.type === 'host' ? arg.kinds : [],
    host: arg.type === 'hostLabel' ? (all.find(({ key }) => key === hostKey)?.name.trim() ?? arg.host) : null,
    choices: choices.map(({ value }) => value),
    choiceLabels: Object.fromEntries(choices.filter(({ value, label }) => value && label && label !== value).map(({ value, label }) => [value, label])),
    multiple,
    separator: multiple ? arg.separator : null,
    min: arg.type === 'number' ? toNumber(min) : null,
    max: arg.type === 'number' ? toNumber(max) : null,
    ...(was !== undefined && was !== arg.name.trim() ? { was } : {}),
  }
}

/** For the API; the fields of a config, except that an unfinished number is a text. */
export const toFields = (draft: ScriptDraft) => ({ ...draft, notifyEnd: draft.runner === 'screen' ? draft.notifyEnd : 'off', args: draft.args.map(toArg) })

/** For the parts of the run page, which show a script of the config. */
export const toScript = (draft: ScriptDraft) => ({ ...toFields(draft), name: draft.name || draft.id || 'New script' }) as ScriptConfig

/** The definition as text: what is not said has its default. */
export function toJson(draft: ScriptDraft): string {
  const script = changedFields(null, toFields({ ...draft, args: draft.args.map((arg) => ({ ...arg, was: undefined })) })) as Record<string, unknown>
  if (script.runner === 'process') delete script.runner
  for (const arg of (script.args ?? []) as Record<string, unknown>[]) {
    if (arg.type === 'text') delete arg.type
    if (arg.format === '{value}') delete arg.format
  }
  return JSON.stringify(script, null, 2)
}

/** Fields are found whatever the case, as the backend does. */
function pick<T extends object>(defaults: T, given: Record<string, unknown>): T {
  const byName = new Map(Object.entries(given).map(([name, value]) => [name.toLowerCase(), value]))
  return Object.fromEntries(Object.entries(defaults).map(([name, value]) => [name, byName.get(name.toLowerCase()) ?? value])) as T
}

/** A definition the backend has checked for unknown fields and wrong types. */
export function fromJson(json: Record<string, unknown>, stored: ScriptConfig | undefined): ScriptDraft {
  const script = pick(emptyScript, json)
  return {
    ...script,
    args: linkHosts(script.args.map((given) => {
      const arg = pick({ name: '', ...emptyArg }, given as unknown as Record<string, unknown>)
      return toArgDraft(arg, stored?.args.some(({ name }) => name === arg.name) ? arg.name : undefined)
    })),
  }
}
