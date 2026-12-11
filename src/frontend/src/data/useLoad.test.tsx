import { act, renderHook, waitFor } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../api/errors';
import { useLoad } from './useLoad';

describe('useLoad', () => {
  it('INV24_a_reload_that_fails_for_a_transient_reason_keeps_the_last_good_data', async () => {
    let calls = 0;
    const load = async () => {
      if (++calls === 1) return 'first';
      throw new ApiError(502);
    };
    const { result } = renderHook(() => useLoad(load));
    await waitFor(() => expect(result.current.state).toEqual({ status: 'ready', data: 'first' }));

    act(() => result.current.reload());
    await waitFor(() => expect(calls).toBe(2));

    expect(result.current.state).toEqual({ status: 'ready', data: 'first' });
  });

  it('a reload that finds the thing gone (404) replaces the data with the error', async () => {
    let calls = 0;
    const load = async () => {
      if (++calls === 1) return 'first';
      throw new ApiError(404);
    };
    const { result } = renderHook(() => useLoad(load));
    await waitFor(() => expect(result.current.state.status).toBe('ready'));

    act(() => result.current.reload());

    await waitFor(() => expect(result.current.state.status).toBe('error'));
  });

  it('a different load starts over instead of showing the previous answer', async () => {
    const loadA = async () => 'A';
    const loadB = () => new Promise<string>(() => undefined);
    const { result, rerender } = renderHook(({ load }) => useLoad(load), { initialProps: { load: loadA } });
    await waitFor(() => expect(result.current.state).toEqual({ status: 'ready', data: 'A' }));

    rerender({ load: loadB });

    expect(result.current.state.status).toBe('loading');
  });
});
