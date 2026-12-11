import { readdirSync, readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';

/** The file's text. (Vite's `?raw` import returns an object for CSS modules under Vitest, so read from disk, relative to the package root where `npm test` runs.) */
const read = (relativeToSrc: string) => readFileSync(`src/${relativeToSrc}`, 'utf8');

const baseCss = read('styles/base.css');
const messagesCss = read('features/messages/messages.module.css');
const layoutCss = read('ui/layout.module.css');
const uiCss = read('ui/ui.module.css');
const shellCss = read('shell/shell.module.css');

/*
 * jsdom has no layout engine, so a long room name cannot be measured here. What can be checked is the CSS contract that
 * keeps it from widening the page: every place the audit found text that could overflow carries the declaration that
 * stops it. A rule removed or renamed fails here, and the visual check (docs/adr/0019) then has to be redone.
 */

/** The declarations of the first rule whose selector is exactly `selector`. */
function declarationsOf(css: string, selector: string): string {
  const start = css.search(new RegExp(`(^|\\n)${selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')} \\{`));
  if (start < 0) throw new Error(`No rule for "${selector}"`);
  const open = css.indexOf('{', start);
  return css.slice(open + 1, css.indexOf('}', open)).replace(/\s+/g, ' ').trim();
}

function expectRule(css: string, selector: string, ...declarations: string[]) {
  const body = declarationsOf(css, selector);
  for (const declaration of declarations) expect(body, `${selector} should declare ${declaration}`).toContain(declaration);
}

describe('Overflow contract', () => {
  it('long_words_in_a_dialog_wrap_and_its_footer_buttons_wrap_instead_of_clipping', () => {
    expectRule(uiCss, '.dialogBody', 'overflow-wrap: anywhere', 'min-width: 0');
    expectRule(uiCss, '.dialogFooter', 'flex-wrap: wrap');
    expectRule(uiCss, '.dialogTitle', 'min-width: 0');
    expectRule(uiCss, '.close', 'flex: none');
  });

  it('a_name_in_a_table_cell_is_capped_on_the_truncating_element_not_on_the_cell', () => {
    expectRule(layoutCss, '.nameCell :global(.truncate)', 'max-width: 16rem');
    expectRule(layoutCss, '.table th,\n.table td', 'overflow-wrap: anywhere');
    expectRule(layoutCss, '.tableWrap', 'overflow-x: auto', 'min-width: 0');
  });

  it('the_centre_column_and_grid_can_shrink_so_long_names_truncate_instead_of_widening_the_page', () => {
    expectRule(shellCss, '.app', 'min-width: 0');
    expectRule(shellCss, '.body', 'minmax(0, 1fr)', 'min-width: 0');
    expectRule(shellCss, '.main', 'min-width: 0');
    expectRule(shellCss, '.pageHeader', 'min-width: 0');
    expectRule(shellCss, '.pageTitleRow', 'min-width: 0');
  });

  it('a_1024_character_room_description_shows_two_lines_in_the_header', () => {
    expectRule(shellCss, '.pageDescription', '-webkit-line-clamp: 2', 'overflow: hidden');
  });

  it('the_room_panel_truncates_the_owner_and_wraps_its_buttons', () => {
    expectRule(shellCss, '.infoOwner', 'min-width: 0');
    expectRule(shellCss, '.infoActions', 'flex-wrap: wrap');
    expectRule(shellCss, '.infoSection', 'min-width: 0');
  });

  it('message_parts_wrap_or_ellipsise_and_an_image_figure_has_no_default_margin', () => {
    expectRule(messagesCss, '.attachment', 'margin: 0', 'min-width: 0');
    expectRule(messagesCss, '.time', 'white-space: nowrap', 'flex: none');
    expectRule(messagesCss, '.quoteAuthor', 'text-overflow: ellipsis', 'white-space: nowrap');
    expectRule(messagesCss, '.quoteText', 'overflow-wrap: anywhere');
    expectRule(messagesCss, '.unavailable', 'overflow-wrap: anywhere');
    expectRule(messagesCss, '.fileName', 'overflow-wrap: anywhere');
    expectRule(messagesCss, '.chipText', 'text-overflow: ellipsis');
    expectRule(messagesCss, '.text', 'min-width: 0');
  });

  it('the_shared_helpers_do_what_the_components_rely_on', () => {
    expectRule(baseCss, '.truncate', 'overflow: hidden', 'text-overflow: ellipsis', 'white-space: nowrap', 'min-width: 0');
    expectRule(baseCss, '.prose-wrap', 'overflow-wrap: anywhere', 'white-space: pre-wrap');
  });

  it('the_drawer_replaces_the_room_panel_below_1024px_and_the_nav_folds_below_720px', () => {
    expect(shellCss).toMatch(/@media \(max-width: 1024px\) \{[\s\S]*\.infoDrawerOpen \{[^}]*position: fixed/);
    expect(shellCss).toMatch(/@media \(max-width: 1024px\) \{[\s\S]*\.infoToggle \{[^}]*display: inline-flex/);
    expect(shellCss).toMatch(/@media \(max-width: 720px\) \{[\s\S]*\.nav \{[^}]*display: none/);
    expect(shellCss).toMatch(/@media \(max-width: 720px\) \{[\s\S]*\.navMore \{[^}]*display: flex/);
  });
});

describe('Design tokens are the only source of colour and type size', () => {
  const sheets = readdirSync('src', { recursive: true })
    .filter((path) => path.endsWith('.css') && !path.endsWith('styles/tokens.css'))
    .map((path) => [path, read(path)] as const);

  it('finds_the_stylesheets_it_is_meant_to_check', () => {
    expect(sheets.length).toBeGreaterThanOrEqual(6);
    expect(sheets.map(([path]) => path)).toContain('shell/shell.module.css');
  });

  it('no_stylesheet_but_tokens_css_has_a_hex_or_rgb_colour', () => {
    const offenders = sheets.flatMap(([path, css]) => [...css.matchAll(/#[0-9a-fA-F]{3,8}\b|rgba?\(|hsla?\(/g)].map((match) => `${path}: ${match[0]}`));

    expect(offenders).toEqual([]);
  });

  it('no_stylesheet_but_tokens_css_sets_a_literal_font_size', () => {
    const offenders = sheets.flatMap(([path, css]) => [...css.matchAll(/font-size:\s*[0-9.]+(?:px|rem|em)/g)].map((match) => `${path}: ${match[0]}`));

    expect(offenders).toEqual([]);
  });
});
