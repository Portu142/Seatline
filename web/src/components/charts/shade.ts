/**
 * Ink coverage for an occupancy. The scale skips the middle on purpose: below half full the cell stays light enough
 * for ink text, from half full it is dark enough for paper text, so the % is readable at ≥4.5:1 in both themes.
 */
export function shade(ratio: number): number {
  return ratio < 0.5 ? 0.06 + 0.56 * ratio : 0.68 + 0.54 * (ratio - 0.5)
}
