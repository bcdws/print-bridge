import { invoke } from '@tauri-apps/api/core';

const OVERLAY_SELECTOR = '[data-window-fit-overlay]';

/**
 * 让 TdPrint 窗口高度刚好包住界面内容：内容高度变化（切换标签、列表增减、打开导入导出对话框）时
 * 通知外壳调整窗口。只在 WebView2 里生效；浏览器和单测里什么都不做。
 */
export function fitWindowToContent(page: HTMLElement, content: HTMLElement): () => void {
  const webview = (window as { chrome?: { webview?: unknown } }).chrome?.webview;
  if (!webview || typeof ResizeObserver === 'undefined') {
    return () => {};
  }

  let lastHeight = 0;
  let frame = 0;
  const report = () => {
    frame = 0;
    let height = content.getBoundingClientRect().height + verticalPadding(page);
    // 导入、导出对话框浮在页面上，窗口至少要放得下它们。
    for (const overlay of page.querySelectorAll<HTMLElement>(OVERLAY_SELECTOR)) {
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
  mutationObserver.observe(page, { childList: true, subtree: true });
  schedule();
  return () => {
    resizeObserver.disconnect();
    mutationObserver.disconnect();
    if (frame) {
      cancelAnimationFrame(frame);
    }
  };
}

function verticalPadding(element: Element): number {
  const style = getComputedStyle(element);
  return parseFloat(style.paddingTop) + parseFloat(style.paddingBottom);
}
