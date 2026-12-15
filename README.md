<img src="app/Assets/logo.png" alt="" width="96" align="right">

# itscopy

Tag en lokal kopi af dine filer fra [itslearning](https://itslearning.com): se alle rum, mapper og filer, vis dem direkte, og hent det du vil have. Hent én gang, og derefter kun det nye.

To måder at bruge det på:

- **`itscopy.exe`**: et Windows-program med mappevisning, forhåndsvisning og flueben til det du vil hente.
- **`itscopy.ps1`**: et PowerShell-script til kommandolinjen og automatisk hentning med Opgavestyring.

De deler backup-mappe, manifest og gemt login, så det du henter med den ene, springer den anden over.

## Programmet

![krav](https://img.shields.io/badge/kræver-Windows%2010%2F11%20·%20.NET%209%20Desktop%20Runtime-blue)

1. Hent `itscopy.exe` under [Releases](../../releases), eller byg den selv (se nedenfor).
2. Start den og log ind med skole (fx `dinskole` for dinskole.itslearning.com), brugernavn og kodeord.
3. Til venstre ser du alle rum og mapper med `hentet/i alt` ved hver. Klik på en fil for at se den til højre:
   PDF, billeder, video og lyd vises direkte, kode og tekst som tekst, og `.zip`/`.tar.gz` som en liste over filerne indeni.
4. Sæt flueben (eller tryk **Vælg alt nyt**) og tryk **Hent valgte**.

Med "Husk login" gemmes kodeordet krypteret med Windows DPAPI i `%APPDATA%\itscopy\cred.xml`, så kun din Windows-bruger på den maskine kan læse det.

## Scriptet

```powershell
# Se hvad der findes, uden at hente
.\itscopy.ps1 -Site dinskole -Username ditbrugernavn -ListOnly

# Hent ét rum
.\itscopy.ps1 -Site dinskole -Username ditbrugernavn -Course '*Programmering*'

# Gem login og hent automatisk hver 6. time
.\itscopy.ps1 -Site dinskole -Username ditbrugernavn -Setup -OutputDir D:\Skole

# Fjern den planlagte opgave og det gemte login
.\itscopy.ps1 -RemoveSetup
```

Se `Get-Help .\itscopy.ps1 -Full` for alle parametre (`-CourseId`, `-FolderId`, `-Cookie`, `-SaveRaw`, `-Force`, …).

## Backup-mappen

```
itslearning-backup\
  <Rum>\<Mappe>\...           filer; sider og links som .url + .html
  <Rum>\...\<Aflevering>\      Aflevering, Opgavefiler og Feedback (filerne fra afleveringen)
  .itscopy-manifest.json       hvad der allerede er hentet
  _logs\hentet.csv             én linje pr. hentet element (åbner i Excel)
  _logs\itscopy_<tid>.log      output fra hver scriptkørsel
```

## Sprog

itscopy findes på dansk og engelsk. Sproget vælges under **Konto → Udseende**. Første gang følger det Windows.

Vil du oversætte til et nyt sprog? Kopiér [`languages/en.json`](languages/en.json), oversæt teksterne og lav en pull request. Se [`languages/README.md`](languages/README.md). Så snart det er på `main`, kan alle hente det i programmet med **Hent sprog fra GitHub**, uden at vente på en ny version.

## Byg selv

Kræver [.NET 9 SDK](https://dotnet.microsoft.com/download).

```powershell
cd app
dotnet publish -c Release -o publish
# -> app\publish\itscopy.exe
```

## Bemærk

- itscopy bruger de samme kald som itslearnings egen hjemmeside med dit eget login. Det er ikke et officielt itslearning-værktøj, og det kan holde op med at virke, hvis itslearning ændrer noget.
- Kun native itslearning-login (brugernavn/kodeord) understøttes. Logger din skole ind via fx Microsoft/UNI-Login, kan scriptet bruges med `-Cookie`.
- Det du henter, er til dit eget brug. Del ikke undervisningsmateriale videre uden lov.
