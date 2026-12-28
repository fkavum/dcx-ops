import { Alert, Button, List, Select, SimpleGrid, Stack, Switch, TextInput } from '@mantine/core'
import { useState, type ChangeEvent } from 'react'
import { channelTypes, useChannelChanges, type ChannelRequest, type ChannelType } from '../../api/notifications'
import type { NotificationChannelConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { FormDialog } from '../../components/FormDialog'
import { SaveBar } from '../../components/SaveBar'
import { SecretInput } from '../../components/SecretInput'

/** How to get what the form asks for. */
const steps: Record<ChannelType, string[]> = {
  telegram: [
    'In Telegram, write /newbot to @BotFather. It answers with the bot token.',
    'Open the chat with your new bot and press Start, or add it to a group.',
    'Write to @userinfobot: it answers with your id, which is the chat id. A group has one too, a negative number.',
  ],
  discord: ['In Discord, open the settings of the channel: Integrations, Webhooks, New webhook.', 'Copy webhook URL.'],
}

interface ChannelDialogProps {
  /** Missing: a new one. */
  channel?: NotificationChannelConfig
  onClose: () => void
}

export function ChannelDialog({ channel, onClose }: ChannelDialogProps) {
  const { save, test } = useChannelChanges()
  const initial = { name: channel?.name ?? '', type: channel?.type ?? ('telegram' as ChannelType), enabled: channel?.enabled ?? true, botToken: '', chatId: channel?.chatId ?? '', webhookUrl: '' }
  const [form, setForm] = useState(initial)
  const dirty = JSON.stringify(form) !== JSON.stringify(initial)
  const change = (part: Partial<typeof form>) => {
    setForm((current) => ({ ...current, ...part }))
    save.reset()
    test.reset()
  }
  // The backend never sends a secret; an untouched field goes back as null, which keeps the stored one.
  const request: ChannelRequest = { original: channel?.name ?? null, form: { ...form, botToken: form.botToken || null, webhookUrl: form.webhookUrl || null } }
  const isTelegram = form.type === 'telegram'
  const isComplete = isTelegram ? !!(form.botToken || channel?.botToken) && !!form.chatId.trim() : !!(form.webhookUrl || channel?.webhookUrl)
  const secret = (field: 'botToken' | 'webhookUrl', example: string) => ({
    withAsterisk: true,
    placeholder: channel?.[field] ? 'stored; type to replace it' : example,
    value: form[field],
    onChange: (event: ChangeEvent<HTMLInputElement>) => change({ [field]: event.currentTarget.value }),
  })

  return (
    <FormDialog title={channel ? `Edit ${channel.name}` : 'Add a notification channel'} dirty={dirty} onClose={onClose}>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          event.stopPropagation()
          save.mutate(request, { onSuccess: onClose })
        }}
      >
        <Stack gap="sm">
          <SimpleGrid cols={2} spacing="sm">
            <TextInput data-autofocus label="Name" withAsterisk description="What refers to it follows a new name" placeholder="Phone" value={form.name} onChange={(event) => change({ name: event.currentTarget.value })} autoComplete="off" />
            <Select label="Kind" description="Where the messages arrive" allowDeselect={false} data={Object.entries(channelTypes).map(([value, label]) => ({ value, label }))} value={form.type} onChange={(type) => type && change({ type: type as ChannelType })} />
          </SimpleGrid>
          <List fz="xs" c="dimmed" type="ordered">
            {steps[form.type].map((step) => (
              <List.Item key={step}>{step}</List.Item>
            ))}
          </List>
          {isTelegram ? (
            <SimpleGrid cols={2} spacing="sm">
              <SecretInput label="Bot token" {...secret('botToken', '1234567890:ABC-def…')} />
              <TextInput label="Chat id" withAsterisk placeholder="123456789" value={form.chatId} onChange={(event) => change({ chatId: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
            </SimpleGrid>
          ) : (
            <SecretInput label="Webhook address" {...secret('webhookUrl', 'https://discord.com/api/webhooks/…')} />
          )}
          <Switch label="On" description="Off: it stays here, but nothing is sent there" checked={form.enabled} onChange={(event) => change({ enabled: event.currentTarget.checked })} />
          <ErrorNote error={save.error ?? test.error} />
          {test.data && !test.isPending && (
            <Alert color={test.data.ok ? 'teal' : 'red'} py="xs" role="status">
              {test.data.message}
            </Alert>
          )}
          <SaveBar canSave={!!form.name.trim() && isComplete && (dirty || !channel)} saving={save.isPending} label={channel ? 'Save' : 'Add'} onCancel={onClose}>
            <Button variant="default" disabled={!isComplete} loading={test.isPending} title="With the values above, saved or not" onClick={() => test.mutate(request)}>
              Send test message
            </Button>
          </SaveBar>
        </Stack>
      </form>
    </FormDialog>
  )
}
