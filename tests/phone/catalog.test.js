// catalog.js by itself: the search, a row's second line and the catalog's date.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { dayOf, factsOf, matches, searchable } from '../../phone/catalog.js';

for (const [typed, title] of [
  // Case, accents and punctuation don't count.
  ['JAWS', 'Jaws'],
  ['amelie', 'Amélie'],
  ['amélie', 'Amelie'],
  ['aeon flux', 'Æon Flux'],
  ['un coeur', 'Un cœur en hiver'],
  ['borning', 'Børning'],
  ['weisse band', 'Das weiße Band'],
  ['wall-e', 'WALL·E'],
  ['mash', 'M*A*S*H'],
  ['m*a*s*h', 'M*A*S*H'],
  ['faceoff', 'Face/Off'],
  ['oceans eleven', 'Ocean\'s Eleven'],
  ['ocean’s eleven', 'Ocean\'s Eleven'], // an iPhone's keyboard curls it
  ['e.t.', 'E.T. the Extra-Terrestrial'],
  ['alien 3', 'Alien³'],

  // & reads as "and", and so does a +.
  ['pride and prejudice', 'Pride & Prejudice'],
  ['pride & prejudice', 'Pride and Prejudice'],
  ['prideandprejudice', 'Pride & Prejudice'],
  ['romeo and juliet', 'Romeo + Juliet'],

  // Every word, in any order and anywhere in a word.
  ['hope star wars', 'Star Wars: A New Hope'],
  ['pider', 'Spider-Man'],
  ['spider man', 'Spider-Man'],
  ['wall e', 'WALL·E'],
  ['off face', 'Face/Off'],

  // With spaces dropped, from all of it or from a part.
  ['spiderman', 'Spider-Man'],
  ['spiderman', 'Spider Man'],
  ['therock', 'The Rock'],
  ['newhope', 'Star Wars: A New Hope'],
  ['starwars hope', 'Star Wars: A New Hope'],
  ['diehard vengeance', 'Die Hard: With a Vengeance'],

  // Roman numerals are numbers too, and so are one to thirteen in words, on either side.
  ['rocky 2', 'Rocky II'],
  ['rocky ii', 'Rocky 2'],
  ['rocky2', 'Rocky II'],
  ['spiderman ii', 'Spider Man 2'],
  ['star wars 4', 'Star Wars: Episode IV - A New Hope'],
  ['star wars iv', 'Star Wars: Episode 4 - A New Hope'],
  ['friday the 13th 10', 'Friday the 13th Part X'],
  ['1 flew over', 'One Flew Over the Cuckoo\'s Nest'],
  ['seven', 'Se7en'],
  ['nine to five', '9 to 5'],
  ['oceans 11', 'Ocean\'s Eleven'],
  ['12 monkeys', 'Twelve Monkeys'],
  ['oceans 13', 'Ocean\'s Thirteen'],
]) {
  test(`matches_${typed}_Finds ${title}`, () => {
    assert.equal(matches(searchable(title), searchable(typed)), true);
  });
}

for (const [typed, title] of [
  ['titanic', 'Jaws'],
  ['jaws titanic', 'Jaws'],
  ['hero', 'The Rock'], // it's in "therock", but not from the start of a word
  ['rocky 3', 'Rocky II'],
  ['1 robot', 'I, Robot'], // a lone I is more often a word than a number
]) {
  test(`matches_${typed}_DoesntFind ${title}`, () => {
    assert.equal(matches(searchable(title), searchable(typed)), false);
  });
}

for (const typed of ['', '  ', '?!', '"-"']) {
  test(`matches_With[${typed}]Typed_FindsEveryTitle`, () => {
    assert.equal(matches(searchable('Jaws'), searchable(typed)), true);
  });
}

for (const [unknown, known, line] of [
  ['Nothing', { year: 1975, rating: 'PG', minutes: 124 }, '1975 · PG · 124 min'],
  ['TheYear', { year: null, rating: 'PG', minutes: 124 }, 'PG · 124 min'],
  ['TheRating', { year: 1975, rating: null, minutes: 124 }, '1975 · 124 min'],
  ['TheMinutes', { year: 1975, rating: 'PG', minutes: null }, '1975 · PG'],
  ['Everything', { year: null, rating: null, minutes: null }, ''],
]) {
  test(`factsOf_With${unknown}Unknown_HasTheRest`, () => {
    assert.equal(factsOf(known), line);
  });
}

for (const [timeZone, day] of [['America/New_York', 'Thu, Dec 31'], ['Europe/London', 'Fri, Jan 1']]) {
  test(`dayOf_AfterMidnightUtcIn ${timeZone}_IsTheDayThere`, () => {
    assert.equal(dayOf('2027-01-01T03:15:00Z', timeZone), day);
  });
}
