/** The first letter or digit of the first and of the last word of a name, in capitals, one character each; undefined when it has none. */
export function initialsOf(name: string): string | undefined {
  // NFKC: a ligature is its letters. The capital of a letter may be several still (« ß »): the first one stands for it.
  const letters = name
    .normalize("NFKC")
    .split(/\s+/)
    .flatMap((word) => word.match(/[\p{L}\p{N}]/u) ?? [])
    .map((letter) => Array.from(letter.toLocaleUpperCase("fr"))[0]);
  return letters.length === 0 ? undefined : [letters[0], ...letters.slice(1).slice(-1)].join("");
}
