/**
 * The two Node file functions the stylesheet contract test needs. tsconfig.app.json loads only the browser types
 * (so app code cannot reach for Node by accident); declaring just these keeps `node:fs` out of everything else.
 */
declare module 'node:fs' {
  export function readFileSync(path: string, encoding: 'utf8'): string;
  export function readdirSync(path: string, options: { recursive: true }): string[];
}
