# Template syntax

Radix recognizes commands whose names begin with `radix`. Commands inside LaTeX comments, `\verb` spans, and `verbatim` environments are left unchanged.

## Values

```latex
\radix{fieldName}
```

Field names start with a letter and may contain letters, digits, `_`, `-`, and dotted segments.

## Declarations

```latex
\radixdeclare{title}{type=text,required=true,max=120,lang=en}
```

Supported options:

- `type`: `text`, `number`, `date`, `boolean`, `list`, or `record`
- `required`: `true` or `false`. The default is `true`.
- `max`: maximum length in Unicode scalar values
- `lang`: a supported language tag

Declarations are removed from the expanded source.

## Repetition

```latex
\radixrepeat{items}{item}
\item \radix{item.name}
\radixendrepeat
```

The collection must be a list. Inside the body, the alias refers to the current item. `\radixindex{item}` inserts the one-based index.

## Conditionals

```latex
\radixif{notes}
\radix{notes}
\radixelse
No notes.
\radixendif
```

A field is true when it is present and not empty. `\radixif{status=ready}` compares the field's textual value with `ready`.

## Escaping

Every inserted value is escaped once:

| Input | Output |
| --- | --- |
| `\` | `\textbackslash{}` |
| `{` `}` | `\{` `\}` |
| `$` `&` `#` `_` `%` | `\$` `\&` `\#` `\_` `\%` |
| `^` | `\textasciicircum{}` |
| `~` | `\textasciitilde{}` |

A single line break becomes a space. Two or more consecutive line breaks become `\par`. Control characters other than tab and line breaks are rejected. Inserted text is not parsed again, so a value cannot introduce a Radix command or a TeX command.

Compilation diagnostics include the original template line and column when the TeX log identifies a generated line. Lines inserted for language setup map to the template's `\begin{document}` line.

## Languages

Supported tags are `en`, `bg`, `cs`, `da`, `de`, `el`, `es`, `et`, `fi`, `fr`, `ga`, `hr`, `hu`, `it`, `lt`, `lv`, `mt`, `nl`, `pl`, `pt`, `ro`, `sk`, `sl`, and `sv`.

Radix loads Babel and calls `\babelprovide` for each declared language before `\begin{document}`. Hyphenation patterns are checked before compilation, except for Maltese, for which TeX Live does not ship patterns. Font selection remains the responsibility of the template.
