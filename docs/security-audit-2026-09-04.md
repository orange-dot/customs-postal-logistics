# Bezbednosna revizija — Customs Postal Logistics

Datum revizije: 2026-09-04  
Revidirani sadržaj: trenutno radno stablo na reviziji `1485799`  
Opseg: .NET servis, Go simulatori, CI/CD, kontejnerski ulazi, tajne i javni artefakti

Status sanacije: svi nalazi su zatvoreni u radnom stablu 2026-09-04.

## Status sanacije

| Nalaz | Status | Implementirana kontrola |
| --- | --- | --- |
| SEC-001 | Zatvoren | Released-handoff zahtev se validira i pretvara u tipizovano domensko stanje pre mailbox-a; neispravan unos vraća `400`, a worker nastavlja da obrađuje narednu validnu poruku. |
| SEC-002 | Zatvoren | Svi Go ulazi su podignuti na 1.26.8; test, race, vet i verzionisani `govulncheck` prolaze. |
| SEC-003 | Zatvoren | Quality lane proverava NuGet i Go advisory baze; Acceptance pre funkcionalnih gate-ova generiše CycloneDX SBOM za obe slike i obara build na svakom High/Critical nalazu. |
| SEC-004 | Zatvoren | Svi non-`scratch` parent image-i zaključani su punim SHA-256 digestom; .NET Alpine OpenSSL paketi dodatno su zaključani na zakrpljene verzije. |
| SEC-005 | Zatvoren | Sve `/simulation/*` rute zahtevaju per-run bearer token; health ostaje javan; bind van loopback-a zahteva eksplicitni opt-in i validan token. |
| SEC-006 | Zatvoren | Repository safety gate sada skenira trenutno stablo i svaki dohvatljiv istorijski Git blob, a CI koristi pun checkout. |
| SEC-007 | Zatvoren | In-memory idempotency ledger ima LRU granicu od 4096 zapisa i regresione testove za evikciju, replay i konflikt. |

Sanacija je urađena obrazac-po-obrazac: nepoverljivi ulazi se ograničavaju pre asinhrone granice, kontrolne rute se fail-closed autentikuju, a supply-chain ulazi i izlazi proveravaju se mašinski. Detalji ispod čuvaju izvorno stanje i obrazloženje svakog nalaza.

## Zaključak

Izvorna revizija nije pronašla kritične ni visoke propuste u podržanom, izolovanom simulacionom opsegu. Pronađena su tri srednja i četiri niska rizika; svi su zatvoreni sanacijom opisanom iznad.

Najvažniji problemi su:

1. neispravan zahtev za released handoff može da izbaci neuhvaćen izuzetak iz pozadinskog servisa i zaustavi host;
2. Go 1.26.5 sadrži pet poznatih ranjivosti do čijih simbola postoje putanje poziva;
3. CI prolazi bez provere poznatih ranjivosti, pa prethodni problem nije bio detektovan standardnim quality gate-om.

| Izvorna ozbiljnost | Broj |
| --- | ---: |
| Kritično | 0 |
| Visoko | 0 |
| Srednje | 3 |
| Nisko | 4 |

Sistem je eksplicitno simulacioni i podrazumevano sluša na loopback adresi ili radi u internim kontejnerskim mrežama. Ocene u ovom izveštaju važe za taj opseg. Izlaganje kontrolnih endpointa nepoverljivoj mreži podiglo bi rizik nalaza SEC-001 i SEC-005.

## Nalazi

### SEC-001 — SREDNJE — Neispravan zahtev može da zaustavi Center Runtime host

**Mapiranje:** [OWASP A10:2025 — Mishandling of Exceptional Conditions](https://owasp.org/Top10/2025/A10_2025-Mishandling_of_Exceptional_Conditions/), [CWE-20](https://cwe.mitre.org/data/definitions/20.html), [CWE-248](https://cwe.mitre.org/data/definitions/248.html)  
**Pouzdanost:** visoka

Endpoint `POST /simulation/v3/released-handoffs` prosleđuje zahtev u mailbox bez prethodne validacije:

- `src/CenterRuntime.Host/IntegratedHost.cs:98-105`
- `src/CenterRuntime.Host/IntegratedCenterRuntimeWorker.cs:161-172`

U `ApplyReleasedHandoffSeedAsync` konstrukcija `TransitId` na liniji 753 nalazi se pre `try/catch` bloka koji počinje na liniji 758. Prazan ili whitespace identifikator zato baca `ArgumentException` van lokalne zaštite. Mailbox petlja na linijama 318-320 nema granicu za izuzetke po poruci, a glavna petlja na linijama 241-258 obrađuje samo očekivano otkazivanje.

Fokusirani lokalni test potvrdio je ponašanje domenskog poziva:

```text
CONFIRMED: ArgumentException: Transit identity cannot be empty. (Parameter 'value')
```

Prema dokumentaciji za [.NET `BackgroundServiceExceptionBehavior`](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.hosting.hostoptions.backgroundserviceexceptionbehavior?view=net-11.0-pp), podrazumevano ponašanje za neobrađen izuzetak pozadinskog servisa je `StopHost`. Zato jedan neispravan zahtev može da naruši dostupnost procesa. Proces nije namerno oboren tokom revizije; zaključak o zaustavljanju hosta zasniva se na potvrđenom izuzetku, pregledanoj putanji propagacije i dokumentovanom ponašanju hosta.

**Preporučena sanacija:**

- validirati i konstruisati sve vrednosne objekte pre upisa zahteva u mailbox;
- obuhvatiti ceo handler granicom koja očekivane validacione greške prevodi u rezultat odbijanja;
- vratiti HTTP `400` za neispravan unos, a `409` samo za validan konflikt stanja;
- dodati regresioni test koji šalje prazan, whitespace i predugačak identifikator, zatim potvrđuje da worker i dalje obrađuje validnu poruku;
- ne rešavati problem globalnim podešavanjem `BackgroundServiceExceptionBehavior=Ignore`, jer bi ono sakrilo neočekivane kvarove.

### SEC-002 — SREDNJE — Go 1.26.5 sadrži poznate ranjivosti standardne biblioteke

**Mapiranje:** [OWASP A03:2025 — Software Supply Chain Failures](https://owasp.org/Top10/2025/A03_2025-Software_Supply_Chain_Failures/)  
**Pouzdanost:** visoka za ranjivu verziju; srednja za iskoristivost svake prijavljene putanje

Go je zaključan na 1.26.5 u sledećim ulazima:

- `simulator/go.mod:5`
- `simulator/Dockerfile:1`
- `.github/workflows/ci.yml:39-44`
- `.github/workflows/acceptance.yml:51-56`
- `scripts/run_ci.py:20-21`

Zvanični `govulncheck` je prijavio pet ranjivosti sa putanjama do pozvanih simbola:

| ID | CVE | Paket / rizik | Ispravka |
| --- | --- | --- | --- |
| [GO-2026-6218](https://pkg.go.dev/vuln/GO-2026-6218) | CVE-2026-56860 | `net/url`, prekomerna CPU potrošnja pri obradi putanje | Go 1.26.6 |
| [GO-2026-6090](https://pkg.go.dev/vuln/GO-2026-6090) | CVE-2026-56862 | `crypto/tls`, neograničene post-handshake KeyUpdate poruke | Go 1.26.6 |
| [GO-2026-6089](https://pkg.go.dev/vuln/GO-2026-6089) | CVE-2026-56853 | `net/http`, timeout ne pokriva nešifrovani HTTP/2 preface | Go 1.26.6 |
| [GO-2026-5972](https://pkg.go.dev/vuln/GO-2026-5972) | CVE-2026-33818 | `encoding/asn1`, iscrpljivanje steka rekurzijom | Go 1.26.6 |
| [GO-2026-5026](https://pkg.go.dev/vuln/GO-2026-5026) | CVE-2026-39821 | IDNA/Punycode validacija ASCII hostova | Go 1.26.6 |

Neke putanje su konzervativne: podržani simulator koristi plaintext interne veze, dok `govulncheck` prati dostupne pozive kroz standardnu biblioteku. To umanjuje trenutnu iskoristivost TLS i ASN.1 nalaza, ali ne menja činjenicu da se binarni fajlovi grade ranjivom verzijom standardne biblioteke.

**Preporučena sanacija:**

- podići sve Go pinove najmanje na 1.26.6, preporučeno na 1.26.8, koja je bila aktuelna patch verzija na dan revizije prema [Go release history](https://go.dev/doc/devel/release);
- ponovo pokrenuti `go test ./...`, `go test -race ./...`, `go vet ./...` i `govulncheck ./...`;
- ponovo izgraditi i potpisati/evidentirati sve Go kontejnerske slike.

### SEC-003 — SREDNJE — CI ne zaustavlja build zbog poznatih ranjivosti

**Mapiranje:** [OWASP A03:2025 — Software Supply Chain Failures](https://owasp.org/Top10/2025/A03_2025-Software_Supply_Chain_Failures/)  
**Pouzdanost:** visoka

Quality lane u `scripts/run_ci.py:72-121` radi zaključani restore, build, testove, race detekciju i `go vet`, ali ne pokreće:

- `govulncheck`;
- NuGet proveru ranjivih direktnih i tranzitivnih paketa;
- skeniranje OS slojeva kontejnera;
- generisanje i proveru SBOM-a.

Posledica je praktično potvrđena: standardni quality i simulator gate-ovi prolaze, dok zaseban `govulncheck` prijavljuje poznate ranjivosti iz SEC-002.

**Preporučena sanacija:**

- dodati verzionisani `govulncheck` u CI i oboriti job kada postoji pozvana ranjiva putanja;
- dodati `dotnet package list CustomsPostalLogistics.sln --vulnerable --include-transitive` i mašinski proveriti rezultat;
- generisati SBOM za obe aplikativne slike i skenirati zaključane digest-e pre acceptance gate-a;
- definisati dokumentovanu, vremenski ograničenu proceduru za izuzetke umesto trajnog allowlistovanja CVE nalaza.

### SEC-004 — NISKO — Parent kontejnerske slike nisu zaključane digestom

**Mapiranje:** OWASP A03:2025, [OWASP A08:2025 — Software or Data Integrity Failures](https://owasp.org/Top10/2025/A08_2025-Software_or_Data_Integrity_Failures/)  
**Pouzdanost:** visoka

`CenterRuntime.Dockerfile:1,31` i `simulator/Dockerfile:1` koriste tagove bez `@sha256` digesta. Acceptance skripte ispravno beleže ID izgrađene slike i digest ulaza (`scripts/run_slice5.py:565-580,641-654`), ali isti Dockerfile na drugom hostu ili u drugom trenutku može da izabere drugačiji parent sadržaj ako se tag promeni.

**Preporučena sanacija:** zaključati build i runtime parent slike digestom, zadržati čitljiv tag uz digest, beležiti parent digest u manifestu i ažurirati ga kontrolisanim dependency PR-om.

### SEC-005 — NISKO — Simulacioni kontrolni endpointi nemaju autentikaciju

**Mapiranje:** [OWASP A01:2025 — Broken Access Control](https://owasp.org/Top10/2025/A01_2025-Broken_Access_Control/), [OWASP A07:2025 — Authentication Failures](https://owasp.org/Top10/2025/A07_2025-Authentication_Failures/)  
**Pouzdanost:** visoka

Endpointi za promenu stanja i čitanje stanja u `IntegratedHost.cs:88-148`, kao i `Program.cs:72-80`, nemaju autentikaciju ni autorizaciju. Trenutni rizik je nizak zato što profili podrazumevano slušaju na `127.0.0.1` (`CenterProfile.cs:41-49`, `IntegratedCenterProfile.cs:52-65`), a compose mreže su interne.

Ako se listen adresa promeni ili napadač dobije pristup internoj mreži, može da ubacuje tranzite, handoff događaje i restrikcije ili da čita operativno simulaciono stanje.

**Preporučena sanacija:** zahtevati eksplicitni unsafe opt-in za bind van loopback-a; zaštititi state-changing i state-dump rute per-run bearer tokenom ili mTLS-om; ostaviti samo minimalne health rute bez autentikacije; odbiti pokretanje profila kada je kombinacija bind-a i zaštite nebezbedna.

### SEC-006 — NISKO — Provera tajni obuhvata radno stablo, ali ne i Git istoriju

**Mapiranje:** OWASP A02:2025 — Security Misconfiguration, OWASP A03:2025  
**Pouzdanost:** visoka

`scripts/check_repository_safety.py:36-48` dobija samo tracked i untracked fajlove trenutnog stabla preko `git ls-files`. To ne ispunjava u potpunosti projektnu pretpostavku da je i Git istorija javna: jednom uklonjena tajna može ostati dostupna u starom commitu.

Ručna provera svih 12 trenutno dostupnih commit-a nije pronašla privatne ključeve, prepoznatljive tokene ni zabranjene credential/evidence fajlove. Nalaz je zato preventivni nedostatak gate-a, ne potvrđeno curenje.

**Preporučena sanacija:** u posebnom CI job-u koristiti pun checkout (`fetch-depth: 0`) i alat za skeniranje cele istorije; zadržati usku allowlistu samo za dokumentovane sintetičke vrednosti poput `simulation-only`.

### SEC-007 — NISKO — In-memory idempotency ledger nema ograničenje rasta

**Mapiranje:** OWASP A10:2025, [CWE-400](https://cwe.mitre.org/data/definitions/400.html)  
**Pouzdanost:** visoka

Generički ledger u `simulator/internal/peerhttp/ledger.go:20-49` čuva svaki novi `requestID` u mapi bez TTL-a, maksimalnog broja zapisa ili mehanizma čišćenja. Dugotrajan simulator ili veliki broj jedinstvenih zahteva može postepeno da iscrpi memoriju. Izolovan, kratkotrajan simulacioni opseg zadržava ocenu na niskom nivou.

**Preporučena sanacija:** uvesti maksimalni kapacitet i TTL/LRU politiku usklađenu sa trajanjem scenarija; dodati metriku veličine ledgera, limit stope zahteva i test ponašanja pri dostizanju kvote.

## Rezultati po slojevima

| Sloj | Rezultat | Napomena |
| --- | --- | --- |
| Paketi i toolchain | Prolazi | Go 1.26.8 `govulncheck` i NuGet direktni/tranzitivni audit nemaju nalaze |
| Tajne i privatni artefakti | Prolazi | Trenutno stablo i svi dohvatljivi istorijski blobovi prolaze automatizovanu proveru |
| Opasni obrasci u kodu | Prolazi | Validacija je pre mailbox granice; negativni test potvrđuje `400` i nastavak rada |
| Autentikacija/autorizacija | Prolazi za simulaciju | Sve kontrolne i state-dump rute zahtevaju per-run bearer token; non-loopback bind je eksplicitno ograničen |
| CORS | Nije primenljivo | Nema browser-facing API zahteva niti uključene CORS politike |
| Zaštita podataka | Prolazi za simulaciju | Podaci i credential vrednosti su sintetički; plaintext transport nije prihvatljiv za produkciju |
| Kontejnerski supply chain | Prolazi | Parent i skener slike su digest-pinned; obe aplikativne slike imaju SBOM i strogi High/Critical gate |

## Potvrđene dobre kontrole

- `check_public_safety.py`, `check_repository_safety.py` i `check_contract_drift.py` prolaze.
- Nisu pronađeni stvarni hardkodovani tokeni, privatni ključevi ili produkcioni credential-i; vrednosti `simulation-only` su eksplicitno sintetičke.
- NuGet direktni i tranzitivni paketi nemaju prijavljene poznate ranjivosti u korišćenom feed-u.
- EF Core/Npgsql pristup koristi LINQ, interpolirani EF SQL ili parametre; nije pronađena SQL konkatenacija iz nepoverljivog unosa.
- JSON dekoderi odbijaju nepoznata polja i višestruke vrednosti, a HTTP tela su ograničena na 64 KiB.
- Mrežni serveri imaju read/write/header/idle timeout-e; binarni protokoli imaju maksimalnu veličinu frame-a.
- Go runtime slika je `scratch`; aplikativni kontejneri koriste non-root korisnike, a compose profili koriste `read_only`, `cap_drop` i interne mreže gde je primenljivo.
- GitHub Actions zavisnosti su zaključane commit SHA vrednostima, `persist-credentials` je isključen, a workflow permission je `contents: read`.
- Restore koristi lock fajlove i `--locked-mode`; host odbija produkcioni profil u podržanom simulatoru.

## Izvršene provere

```text
python3 scripts/run_ci.py                                      PASS
  NuGet direktni i tranzitivni vulnerability audit             PASS (0 nalaza)
  govulncheck v1.7.0 -show verbose ./...                        PASS (0 nalaza)
  go test / race / vet i .NET provere                           PASS
  istorijski i current-tree repository safety scan             PASS
python3 scripts/run_container_security.py                       PASS
  CycloneDX SBOM + strogi High/Critical scan, Center Runtime    PASS
  CycloneDX SBOM + strogi High/Critical scan, simulator         PASS
python3 scripts/run_slice.py --slice 5                          PASS
  unauthenticated control request                               401
  malformed authenticated released handoff                     400
  valid handoff nakon odbijanja                                 PASS
```

Svaki runner zapisuje vremenski označen manifest i detaljne logove pod ignorisanim `artifacts/` stablom. Source-tree digest provera sprečava da acceptance dokaz bude pripisan drugom sadržaju radnog stabla.

## Završeni prioriteti sanacije

1. **P0 završen:** SEC-001 je popravljen, a Go je podignut na 1.26.8.
2. **P1 završen:** advisory, SBOM i image CVE gate-ovi su obavezni, a parent slike digest-pinned.
3. **P2 završen:** simulacione rute su autentikovane, istorija se skenira i ledger je memorijski ograničen.

## Ograničenja revizije

Ovo ostaje pregled koda i supply-chain-a sa ciljanim lokalnim dinamičkim i Compose testovima, a ne pun penetracioni test. Nije rađen autentikovani produkcioni test jer projekat nema podržan produkcioni profil. SBOM i image sken pokrivaju izgrađene slike i poznate ranjivosti iz korišćene Grype baze; nisu dokaz odsustva nepoznatih ranjivosti. Radno stablo je već sadržalo nevezane, nezavršene izmene; one su očuvane.
