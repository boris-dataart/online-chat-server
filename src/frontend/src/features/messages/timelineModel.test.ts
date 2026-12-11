import { describe, expect, it } from 'vitest';
import { message } from '../../test/fakeApi';
import { buildRows, computeWindow, EstimatedRowHeight, offsetOfRow, rowAt } from './timelineModel';

const flat = () => EstimatedRowHeight;

describe('timeline rows', () => {
  it('groups consecutive messages of one author within five minutes under one header', () => {
    const rows = buildRows([
      message({ id: 1, authorId: 'a', createdAt: '2026-03-01T10:00:00Z' }),
      message({ id: 2, authorId: 'a', createdAt: '2026-03-01T10:02:00Z' }),
      message({ id: 3, authorId: 'b', createdAt: '2026-03-01T10:03:00Z' }),
      message({ id: 4, authorId: 'b', createdAt: '2026-03-01T10:09:00Z' }),
    ]);
    expect(rows.map((r) => r.showHeader)).toEqual([true, false, true, true]);
  });

  it('starts a new day with a separator and a header', () => {
    const rows = buildRows([
      message({ id: 1, authorId: 'a', createdAt: '2026-03-01T12:00:00' }),
      message({ id: 2, authorId: 'a', createdAt: '2026-03-01T12:01:00' }),
      message({ id: 3, authorId: 'a', createdAt: '2026-03-02T12:01:00' }),
    ]);
    expect(rows.map((r) => r.showDay)).toEqual([true, false, true]);
    expect(rows[2]!.showHeader).toBe(true);
  });

  it('a prepended older message never changes the grouping of the rows below it', () => {
    const base = [message({ id: 5, authorId: 'a', createdAt: '2026-03-01T10:00:00Z' }), message({ id: 6, authorId: 'a', createdAt: '2026-03-01T10:01:00Z' })];
    const before = buildRows(base);
    const after = buildRows([message({ id: 4, authorId: 'z', createdAt: '2026-03-01T09:59:00Z' }), ...base]);
    expect(after.slice(1).map((r) => r.showHeader)).toEqual([true, false]);
    expect(before.map((r) => r.showHeader)).toEqual([true, false]);
  });
});

describe('row window (INV-05: very large histories stay usable)', () => {
  it('renders a bounded number of rows out of 10,000 whatever the scroll position', () => {
    const count = 10_000;
    for (const scrollTop of [0, 1_234, 250_000, count * EstimatedRowHeight - 600]) {
      const win = computeWindow({ count, heightAt: flat, scrollTop, viewportHeight: 600, pinned: false });
      expect(win.end - win.start).toBeLessThanOrEqual(60);
      // Spacers stand in for every row that is not rendered, so the total height is unchanged.
      expect(win.topSpace + (win.end - win.start) * EstimatedRowHeight + win.bottomSpace).toBe(count * EstimatedRowHeight);
    }
  });

  it('pinned to the bottom renders the newest rows and an empty bottom spacer', () => {
    const win = computeWindow({ count: 10_000, heightAt: flat, scrollTop: 0, viewportHeight: 600, pinned: true });
    expect(win.end).toBe(10_000);
    expect(win.bottomSpace).toBe(0);
    expect(win.end - win.start).toBeLessThanOrEqual(60);
  });

  it('honours measured heights, and a short history is rendered whole', () => {
    const heights = [100, 20, 300, 40];
    const win = computeWindow({ count: 4, heightAt: (i) => heights[i]!, scrollTop: 0, viewportHeight: 600, pinned: false });
    expect(win).toEqual({ start: 0, end: 4, topSpace: 0, bottomSpace: 0 });
    expect(offsetOfRow(2, (i) => heights[i]!)).toBe(120);
    expect(rowAt(4, (i) => heights[i]!, 130)).toEqual({ index: 2, offset: 10 });
  });

  it('an empty list has an empty window', () => {
    expect(computeWindow({ count: 0, heightAt: flat, scrollTop: 0, viewportHeight: 600, pinned: true })).toEqual({
      start: 0,
      end: 0,
      topSpace: 0,
      bottomSpace: 0,
    });
  });
});
