namespace Radix.Templates

open System
open System.Collections.Generic
open System.Globalization

/// <summary>Describes one supported document language.</summary>
type internal LanguageInfo =
    { Tag: string
      BabelName: string
      CultureName: string
      PatternFile: string
      Script: string }

/// <summary>Language metadata for English and the official languages of the European Union.</summary>
module internal Languages =
    let private languages =
        [| { Tag = "en"; BabelName = "english"; CultureName = "en-GB"; PatternFile = "hyph-en-gb.tex"; Script = "Latn" }
           { Tag = "bg"; BabelName = "bulgarian"; CultureName = "bg-BG"; PatternFile = "hyph-bg.tex"; Script = "Cyrl" }
           { Tag = "cs"; BabelName = "czech"; CultureName = "cs-CZ"; PatternFile = "hyph-cs.tex"; Script = "Latn" }
           { Tag = "da"; BabelName = "danish"; CultureName = "da-DK"; PatternFile = "hyph-da.tex"; Script = "Latn" }
           { Tag = "de"; BabelName = "german"; CultureName = "de-DE"; PatternFile = "hyph-de-1996.tex"; Script = "Latn" }
           { Tag = "el"; BabelName = "greek"; CultureName = "el-GR"; PatternFile = "hyph-el-monoton.tex"; Script = "Grek" }
           { Tag = "es"; BabelName = "spanish"; CultureName = "es-ES"; PatternFile = "hyph-es.tex"; Script = "Latn" }
           { Tag = "et"; BabelName = "estonian"; CultureName = "et-EE"; PatternFile = "hyph-et.tex"; Script = "Latn" }
           { Tag = "fi"; BabelName = "finnish"; CultureName = "fi-FI"; PatternFile = "hyph-fi.tex"; Script = "Latn" }
           { Tag = "fr"; BabelName = "french"; CultureName = "fr-FR"; PatternFile = "hyph-fr.tex"; Script = "Latn" }
           { Tag = "ga"; BabelName = "irish"; CultureName = "ga-IE"; PatternFile = "hyph-ga.tex"; Script = "Latn" }
           { Tag = "hr"; BabelName = "croatian"; CultureName = "hr-HR"; PatternFile = "hyph-hr.tex"; Script = "Latn" }
           { Tag = "hu"; BabelName = "hungarian"; CultureName = "hu-HU"; PatternFile = "hyph-hu.tex"; Script = "Latn" }
           { Tag = "it"; BabelName = "italian"; CultureName = "it-IT"; PatternFile = "hyph-it.tex"; Script = "Latn" }
           { Tag = "lt"; BabelName = "lithuanian"; CultureName = "lt-LT"; PatternFile = "hyph-lt.tex"; Script = "Latn" }
           { Tag = "lv"; BabelName = "latvian"; CultureName = "lv-LV"; PatternFile = "hyph-lv.tex"; Script = "Latn" }
           { Tag = "mt"; BabelName = "maltese"; CultureName = "mt-MT"; PatternFile = ""; Script = "Latn" }
           { Tag = "nl"; BabelName = "dutch"; CultureName = "nl-NL"; PatternFile = "hyph-nl.tex"; Script = "Latn" }
           { Tag = "pl"; BabelName = "polish"; CultureName = "pl-PL"; PatternFile = "hyph-pl.tex"; Script = "Latn" }
           { Tag = "pt"; BabelName = "portuguese"; CultureName = "pt-PT"; PatternFile = "hyph-pt.tex"; Script = "Latn" }
           { Tag = "ro"; BabelName = "romanian"; CultureName = "ro-RO"; PatternFile = "hyph-ro.tex"; Script = "Latn" }
           { Tag = "sk"; BabelName = "slovak"; CultureName = "sk-SK"; PatternFile = "hyph-sk.tex"; Script = "Latn" }
           { Tag = "sl"; BabelName = "slovene"; CultureName = "sl-SI"; PatternFile = "hyph-sl.tex"; Script = "Latn" }
           { Tag = "sv"; BabelName = "swedish"; CultureName = "sv-SE"; PatternFile = "hyph-sv.tex"; Script = "Latn" } |]

    let private byTag =
        languages
        |> Array.map (fun language -> language.Tag, language)
        |> readOnlyDict

    /// <summary>Gets every supported language.</summary>
    let All = languages :> IReadOnlyList<LanguageInfo>

    /// <summary>Normalizes a language tag to its primary subtag.</summary>
    let Normalize(tag: string) =
        if String.IsNullOrWhiteSpace tag then
            None
        else
            let primary = (tag.Trim().Split([| '-'; '_' |]).[0]).ToLowerInvariant()
            if byTag.ContainsKey primary then Some primary else None

    /// <summary>Looks up a supported language.</summary>
    let TryGet(tag: string) =
        match Normalize tag with
        | Some normalized -> Some byTag[normalized]
        | None -> None

    /// <summary>Gets the culture used to format numbers and dates.</summary>
    let Culture(tag: string) =
        match TryGet tag with
        | Some language -> CultureInfo.GetCultureInfo language.CultureName
        | None -> CultureInfo.InvariantCulture
