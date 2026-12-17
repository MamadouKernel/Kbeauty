/**
 * Top of an axis that starts at zero: the next round number, always even so that the middle tick of a count is a whole number.
 */
export function niceMax(max: number): number {
  if (max <= 2) {
    return 2;
  }

  const power = 10 ** Math.floor(Math.log10(max));
  return [1, 2, 4, 6, 8, 10].map((m) => m * power).find((top) => top >= max && top % 2 === 0)!;
}

/** About `wanted` positions spread over the axis, the last one always included: it is the current day or month. */
export function tickIndexes(count: number, wanted: number): number[] {
  const step = Math.max(1, Math.ceil((count - 1) / (wanted - 1)));
  const ticks: number[] = [];
  for (let i = count - 1; i >= 0; i -= step) {
    ticks.unshift(i);
  }

  return ticks;
}
