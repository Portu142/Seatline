const LINE_HEIGHT = 18
const PADDING = 14

/** Between a mark and its tooltip, in pixels. */
export const TOOLTIP_GAP = 8

/** How tall a tooltip of this many lines is, in pixels. */
export const tooltipHeight = (lines: number) => lines * LINE_HEIGHT + PADDING
