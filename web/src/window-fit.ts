import { invoke } from '@tauri-apps/api/core';

const OVERLAY_SELECTOR = '[data-window-fit-overlay]';

/**
 * 让 TdPrint 窗口高度刚好包住界面内容：内容高度变化（切换标签、列表增减、打开导入导出对话框）时
 * 通知外壳调整窗口。只在 WebView2 里生效；浏览器和单测里什么都不做。
 */
export interface WindowFitOptions {
  /** 内容以外还要放得下的最小高度（例如侧栏的导航和状态卡片）。 */
  minHeight?: () => number;
}

export function fitWindowToContent(
  page: HTMLElement,
  content: HTMLElement,
  options: WindowFitOptions = {},
): () => void {
  const webview = (window as { chrome?: { webview?: unknown } }).chrome?.webview;
  if (!webview || typeof ResizeObserver === 'undefined') {
    return () => {};
  }

  let lastHeight = 0;
  let frame = 0;
  const report = () => {
    frame = 0;
    let height = content.getBoundingClientRect().height + verticalPadding(page);
    height = Math.max(height, options.minHeight?.() ?? 0);
    // 导入、导出对话框浮在页面上，窗口至少要放得下它们。
    for (const overlay of document.querySelectorAll<HTMLElement>(OVERLAY_SELECTOR)) {
      const dialog = overlay.firstElementChild;
      if (dialog) {
        height = Math.max(height, dialog.getBoundingClientRect().height + verticalPadding(overlay));
      }
    }
    height = Math.ceil(height);
    if (height === lastHeight) {
      return;
    }
    lastHeight = height;
    invoke('window_fit_content', { height }).catch(() => {});
  };
  const schedule = () => {
    if (!frame) {
      frame = requestAnimationFrame(report);
    }
  };

  const resizeObserver = new ResizeObserver(schedule);
  resizeObserver.observe(content);
  const mutationObserver = new MutationObserver(schedule);
  mutationObserver.observe(document.body, { childList: true, subtree: true });
  schedule();
  return () => {
    resizeObserver.disconnect();
    mutationObserver.disconnect();
    if (frame) {
      cancelAnimationFrame(frame);
    }
  };
}

/** 纵向排列的子元素自然高度之和（含间距和内边距），不受元素自身被拉伸的影响。 */
export function stackedHeight(element: Element): number {
  const style = getComputedStyle(element);
  const children = Array.from(element.children);
  const gap = parseFloat(style.rowGap) || 0;
  let height = verticalPadding(element) + gap * Math.max(children.length - 1, 0);
  for (const child of children) {
    height += child.getBoundingClientRect().height;
  }
  return height;
}

function verticalPadding(element: Element): number {
  const style = getComputedStyle(element);
  return parseFloat(style.paddingTop) + parseFloat(style.paddingBottom);
}
