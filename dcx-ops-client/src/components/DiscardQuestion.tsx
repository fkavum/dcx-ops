import { Button, Group, Modal, Stack, Text } from '@mantine/core'

/** "Leave without saving?" Used by useUnsavedChanges and FormDialog. */
export function DiscardQuestion({ opened, onStay, onDiscard }: { opened: boolean; onStay: () => void; onDiscard: () => void }) {
  return (
    <Modal opened={opened} onClose={onStay} title="Leave without saving?" centered zIndex={300}>
      <Stack gap="sm">
        <Text fz="sm">What you changed here is not saved yet.</Text>
        <Group justify="flex-end" gap="xs">
          <Button variant="default" data-autofocus onClick={onStay}>
            Go on editing
          </Button>
          <Button color="red" onClick={onDiscard}>
            Discard changes
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}
