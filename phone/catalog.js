// What the phone app does with catalog.json that needs no page, so Node can test it: the search, a row's second line
// and the catalog's date. A wrong "no" is how someone buys a DVD twice, so the search lets in more rather than less.

// II to X and "one" to "thirteen", as the numbers they stand for. A lone I is left alone, since it's more often a word,
// as in I, Robot.
const numbers = new Map([
  ...['ii', 'iii', 'iv', 'v', 'vi', 'vii', 'viii', 'ix', 'x'].map((numeral, i) => [numeral, String(i + 2)]),
  ...['one', 'two', 'three', 'four', 'five', 'six', 'seven', 'eight', 'nine', 'ten', 'eleven', 'twelve', 'thirteen']
    .map((word, i) => [word, String(i + 1)]),
]);

// Letters that stay whole when the accents come off, and what people type for them: "aeon" finds Æon Flux.
const plainLetters = { æ: 'ae', œ: 'oe', ø: 'o', ß: 'ss' };

// A title, or what was typed, in the form matches() compares: without its case, accents and punctuation, and with a
// second spelling whose numerals and number words are numbers.
export function searchable(text) {
  const words = wordsOf(text);
  const numbered = words.map(word => numbers.get(word) ?? word);
  return {
    words,
    numbered,
    text: words.join(' '),
    // From the start of each word to the title's end, with the spaces dropped: "therock" and "rock".
    runs: [words, numbered].flatMap(spelling => spelling.map((_, i) => spelling.slice(i).join(''))),
  };
}

// Whether a title has every word that was typed, in any order. Each can be anywhere in one of the title's words, or run
// several of them together from the start of one: "starwars" finds Star Wars, but "hero" doesn't find The Rock.
export function matches(title, typed) {
  const has = word => title.text.includes(word) || title.runs.some(run => run.startsWith(word));
  return typed.words.every((word, i) => has(word) || has(typed.numbered[i]));
}

// A row's second line, such as "1975 · PG · 124 min", without whatever isn't known.
export function factsOf({ year, rating, minutes }) {
  const length = minutes === null ? null : `${minutes} min`;
  return [year, rating, length].filter(fact => fact !== null).join(' · ');
}

// The day a catalog was written, such as "Thu, Dec 31", in the phone's own time unless a test names a zone. It reads
// the same whatever language the phone is set to.
export function dayOf(generatedAt, timeZone) {
  return new Date(generatedAt)
    .toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric', timeZone });
}

function wordsOf(text) {
  return text
    .normalize('NFKD') // é becomes an e and an accent, and ³ becomes 3
    .toLowerCase()
    .replace(/[æœøß]/g, letter => plainLetters[letter])
    .replace(/[&+]/g, ' and ') // Pride & Prejudice, and Romeo + Juliet
    .replace(/[^\p{L}\p{N}\s]/gu, '') // the accents and the punctuation
    .split(/\s+/)
    .filter(word => word !== '');
}
