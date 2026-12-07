<script setup lang="ts">
/** 设置分组：标题 + 一组 SettingRow，行之间用分隔线隔开（Windows 设置页的样式）。 */
defineProps<{ title?: string }>();
</script>

<template>
  <section class="grid gap-2">
    <h2 v-if="title" class="px-1 text-xs font-semibold tracking-wide text-muted-foreground">
      {{ title }}
    </h2>
    <div class="divide-y overflow-hidden rounded-lg border bg-card shadow-xs">
      <slot />
    </div>
  </section>
</template>
