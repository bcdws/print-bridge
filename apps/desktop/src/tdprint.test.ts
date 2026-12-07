import { describe, expect, it } from 'vitest';
import { errorText } from '@/tdprint';

describe('errorText', () => {
  it('shows the message of a Tauri command error object', () => {
    expect(errorText({ kind: 'Runtime', message: 'paper not found' }, '测试打印失败')).toBe(
      '测试打印失败：paper not found',
    );
  });

  it('shows string and Error rejections', () => {
    expect(errorText('printer offline', 'Test print failed')).toBe(
      'Test print failed: printer offline',
    );
    expect(errorText(new Error('boom'), '测试打印失败')).toBe('测试打印失败：boom');
  });

  it('falls back when there is no detail', () => {
    expect(errorText(undefined, '测试打印失败')).toBe('测试打印失败');
    expect(errorText({}, '测试打印失败')).toBe('测试打印失败');
    expect(errorText('  ', '测试打印失败')).toBe('测试打印失败');
  });
});
