/** One change people would notice, in plain words. id is the date plus a two-digit number for that day. */
export interface Update {
  id: string;
  title: string;
  text: string;
}

/** Newest first. Add a line here for each change people would notice; the what's-new panel shows the ones a visitor has not seen. */
export const UPDATES: readonly Update[] = [
  {
    id: '2026-12-17.01',
    title: 'Made for phones',
    text: 'On a phone your code shows first, the options fold into three groups, and Download sits in a bar at the bottom, with Share where your phone supports it.',
  },
  {
    id: '2026-12-09.01',
    title: 'Your logo, your size',
    text: 'Put your PNG, JPG or SVG logo in the middle of the code, and pick a size from small up to print.',
  },
];
