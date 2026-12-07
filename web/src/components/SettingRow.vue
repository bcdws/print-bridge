<script setup lang="ts">
/** 一行设置：左边名称和说明，右边控件。 */
defineProps<{
  label: string;
  description?: string;
  /** 控件的 id，点名称时聚焦控件。 */
  for?: string;
}>();
</script>

<template>
  <div class="flex min-h-16 items-center justify-between gap-6 px-4 py-3">
    <div class="grid min-w-0 gap-0.5">
      <label :for="$props.for" class="text-sm font-medium">{{ label }}</label>
      <p v-if="description || $slots.description" class="text-xs text-muted-foreground">
        <slot name="description">{{ description }}</slot>
      </p>
    </div>
    <div class="flex shrink-0 items-center gap-2">
      <slot />
    </div>
  </div>
</template>
