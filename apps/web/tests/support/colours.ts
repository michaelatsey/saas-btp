// What a hard-coded colour looks like in a screen's source or in a stylesheet: the forms the theme's
// checks refuse outside the registry item (design/field-interface-rules.md, "The theme").

// Tailwind's own palette (https://tailwindcss.com/docs/colors) and its fixed colours: a class using
// one of them draws a colour the registry item does not hold.
const PALETTE =
  "slate|gray|zinc|neutral|stone|red|orange|amber|yellow|lime|green|emerald|teal|cyan|sky|blue|indigo|violet|purple|fuchsia|pink|rose|mauve|olive|mist|taupe";
const UTILITIES =
  "bg|text|border|border-[xytrbl]|border-[se]|ring|ring-offset|outline|fill|stroke|from|via|to|decoration|divide|accent|caret|shadow|inset-shadow|placeholder";

// The named colours of CSS Color Module Level 4 (https://www.w3.org/TR/css-color-4/#named-colors),
// without transparent and currentcolor, which draw no colour of their own.
export const NAMED_COLOURS = [
  "aliceblue", "antiquewhite", "aqua", "aquamarine", "azure", "beige", "bisque", "black", "blanchedalmond", "blue",
  "blueviolet", "brown", "burlywood", "cadetblue", "chartreuse", "chocolate", "coral", "cornflowerblue", "cornsilk",
  "crimson", "cyan", "darkblue", "darkcyan", "darkgoldenrod", "darkgray", "darkgreen", "darkgrey", "darkkhaki",
  "darkmagenta", "darkolivegreen", "darkorange", "darkorchid", "darkred", "darksalmon", "darkseagreen",
  "darkslateblue", "darkslategray", "darkslategrey", "darkturquoise", "darkviolet", "deeppink", "deepskyblue",
  "dimgray", "dimgrey", "dodgerblue", "firebrick", "floralwhite", "forestgreen", "fuchsia", "gainsboro",
  "ghostwhite", "gold", "goldenrod", "gray", "green", "greenyellow", "grey", "honeydew", "hotpink", "indianred",
  "indigo", "ivory", "khaki", "lavender", "lavenderblush", "lawngreen", "lemonchiffon", "lightblue", "lightcoral",
  "lightcyan", "lightgoldenrodyellow", "lightgray", "lightgreen", "lightgrey", "lightpink", "lightsalmon",
  "lightseagreen", "lightskyblue", "lightslategray", "lightslategrey", "lightsteelblue", "lightyellow", "lime",
  "limegreen", "linen", "magenta", "maroon", "mediumaquamarine", "mediumblue", "mediumorchid", "mediumpurple",
  "mediumseagreen", "mediumslateblue", "mediumspringgreen", "mediumturquoise", "mediumvioletred", "midnightblue",
  "mintcream", "mistyrose", "moccasin", "navajowhite", "navy", "oldlace", "olive", "olivedrab", "orange",
  "orangered", "orchid", "palegoldenrod", "palegreen", "paleturquoise", "palevioletred", "papayawhip", "peachpuff",
  "peru", "pink", "plum", "powderblue", "purple", "rebeccapurple", "red", "rosybrown", "royalblue", "saddlebrown",
  "salmon", "sandybrown", "seagreen", "seashell", "sienna", "silver", "skyblue", "slateblue", "slategray",
  "slategrey", "snow", "springgreen", "steelblue", "tan", "teal", "thistle", "tomato", "turquoise", "violet",
  "wheat", "white", "whitesmoke", "yellow", "yellowgreen",
].join("|");

// A literal colour value: hexadecimal or a colour function. A mix of the theme's own variables
// (color-mix(in oklch, var(--a), var(--b))) is the theme's, and is not one.
export const LITERAL = /(?<![\w&/])#[0-9a-fA-F]{3,8}\b(?![\w-])|\b(?:rgba?|hsla?|oklch|oklab|lab|lch|color|hwb)\(/;

// A named colour as a CSS value: after the colon of a declaration, or among a value's words.
export const NAMED_IN_CSS_VALUE = new RegExp(`(?<![\\w-])(?:${NAMED_COLOURS})(?![\\w-])`, "i");

/** The forms of a hard-coded colour in TypeScript, TSX or a Tailwind class list. */
const IN_SOURCE = [
  new RegExp(`(?<![\\w-])(?:${UTILITIES})-(?:${PALETTE})-\\d{2,3}\\b`),
  new RegExp(`(?<![\\w-])(?:${UTILITIES})-(?:black|white)\\b`),
  // A literal colour anywhere: an arbitrary value (bg-[#fff], ring-[oklch(...)],
  // bg-[color-mix(in_oklch,#fff,...)]), an inline style (style={{ color: "#fff" }}).
  LITERAL,
  // A named colour as an arbitrary value (bg-[red]) or an inline style value (color: "red").
  new RegExp(`\\[(?:${NAMED_COLOURS})\\]`, "i"),
  new RegExp(
    `\\b(?:color|background(?:Color)?|border\\w*Color|borderColor|fill|stroke|outline(?:Color)?|accentColor|caretColor|textDecorationColor)\\s*:\\s*["'\`](?:${NAMED_COLOURS})\\b`,
    "i",
  ),
];

/** The lines of a source text that hold a hard-coded colour. */
export function hardCodedColours(text: string): string[] {
  return text
    .split("\n")
    .filter((line) => !line.includes("@import"))
    .filter((line) => IN_SOURCE.some((re) => re.test(line)));
}
