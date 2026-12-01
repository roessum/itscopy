# Sprog / Languages

itscopy henter alle sine tekster fra filerne her. `da.json` (dansk) er grundsproget: mangler en tekst i et andet sprog, vises den danske.

*All of itscopy's texts come from the files in this folder. `da.json` (Danish) is the base language: any text missing from another language falls back to Danish.*

## Tilføj et sprog / Add a language

1. Kopiér `en.json` og giv den sprogets kode som navn, fx `de.json` (tysk), `sv.json` (svensk), `nb.json` (norsk), `uk.json` (ukrainsk).
   *Copy `en.json` and name it after the language code, e.g. `de.json`, `sv.json`, `nb.json`, `uk.json`.*
2. Ret `_name` til sprogets eget navn (fx `Deutsch`), `_english_name` til det engelske navn, og skriv dig selv i `_authors`.
   *Set `_name` to the language's own name, `_english_name` to the English name, and add yourself to `_authors`.*
3. Oversæt teksterne til højre for kolon. **Ret ikke nøglerne** til venstre.
   *Translate the texts to the right of the colon. **Don't change the keys** on the left.*
4. Lad `{0}`, `{1}` osv. stå. Det er pladser, hvor programmet sætter tal og navne ind. `\n` er et linjeskift.
   *Keep `{0}`, `{1}` etc. They are placeholders for numbers and names. `\n` is a line break.*
5. Lav en pull request på GitHub. Du kan gøre det helt i browseren: tryk **Add file → Create new file** i mappen `languages`.
   *Open a pull request on GitHub. You can do it all in the browser: press **Add file → Create new file** in the `languages` folder.*

Så snart filen er på `main`, kan alle hente sproget i itscopy under **Konto → Udseende → Hent sprog fra GitHub**. Næste version bygger det også ind i programmet.

*As soon as the file is on `main`, everyone can get it in itscopy under **Account → Appearance → Get languages from GitHub**. The next version also builds it into the program.*

## Tjek din fil / Check your file

Filen skal være gyldig JSON (husk komma mellem linjerne og `\"` for anførselstegn i en tekst). Du kan tjekke den på fx jsonlint.com.

*The file must be valid JSON (remember commas between lines and `\"` for quotes inside a text). You can check it at e.g. jsonlint.com.*
