/** 替代 `@tauri-apps/api/window`：只实现首次使用引导用到的可见、焦点状态。 */

type UnlistenFn = () => void;

interface FocusEvent {
  payload: boolean;
}

export interface CurrentWindow {
  isVisible(): Promise<boolean>;
  isFocused(): Promise<boolean>;
  onFocusChanged(handler: (event: FocusEvent) => void): Promise<UnlistenFn>;
}

const currentWindow: CurrentWindow = {
  isVisible: async () => document.visibilityState === 'visible',
  isFocused: async () => document.hasFocus(),
  onFocusChanged: async (handler) => {
    const onFocus = () => handler({ payload: true });
    const onBlur = () => handler({ payload: false });
    window.addEventListener('focus', onFocus);
    window.addEventListener('blur', onBlur);
    return () => {
      window.removeEventListener('focus', onFocus);
      window.removeEventListener('blur', onBlur);
    };
  },
};

export function getCurrentWindow(): CurrentWindow {
  return currentWindow;
}
