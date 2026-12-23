using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;
using TerenSimulatorApi.Models;
using TerenSimulatorApi.Services;

namespace TerenSimulatorApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class TerenController : ControllerBase
    {
        private readonly RedisService _redisService;
        private readonly INeo4jService _neo4jService;

        public TerenController(RedisService redisService, INeo4jService neo4jService)
        {
            _redisService = redisService;
            _neo4jService = neo4jService;
        }

        [HttpPost("obradi-teren")]
        public async Task<IActionResult> ObradiTeren([FromBody] GridRequestDto request)
        {
            byte[] bajtNiz = request.ToByteArray();
            
            var teren = new Teren(request.Sirina, request.Visina, bajtNiz);
            
            // OBAVEZNO pozivamo analizu da se popune Ostrva i Veze unutar objekta Teren!
            teren.DetektujOstrva();
            var veze = teren.PronadjiVezeMostova();

            var rezultat = new PodaciGrida
            {
                Sirina = request.Sirina,
                Visina = request.Visina,
                GridBitMemorija = PodaciGrida.FromByteArray(bajtNiz, request.Sirina, request.Visina), // Vraćamo čist int[] ka JS-u
                Ostrva = teren.Ostrva,
                Veze = veze
            };

            if (request.PrethodnoGridBitMemorija != null &&
                request.PrethodnoGridBitMemorija.Length == request.Sirina * request.Visina)
            {
                await _redisService.SacuvajUndoAsync(request.IstorijaId, new PodaciGrida
                {
                    Sirina = request.Sirina,
                    Visina = request.Visina,
                    GridBitMemorija = request.PrethodnoGridBitMemorija
                });
            }

            return Ok(rezultat);
        }

        [HttpPost("snimi/{naziv}")]
        public async Task<IActionResult> SnimiNivo(string naziv, [FromBody] GridRequestDto request)
        {
            byte[] bajtNiz = request.ToByteArray();
            var teren = new Teren(request.Sirina, request.Visina, bajtNiz);
            
            // OBAVEZNO pozivamo analizu i za snimanje u baze 
            // da bi imali ažurirane podatke o ostrvima i vezama!
            teren.DetektujOstrva();
            var veze = teren.PronadjiVezeMostova();

            var podaci = new PodaciGrida
            {
                Sirina = request.Sirina,
                Visina = request.Visina,
                GridBitMemorija = PodaciGrida.FromByteArray(bajtNiz, request.Sirina, request.Visina), // Vraćamo čist int[] ka JS-u
                Ostrva = teren.Ostrva,
                Veze = veze
            };

            string? backupId = await _redisService.SnimiNivoAsync(naziv, podaci);
            await _neo4jService.SnimiGrafZaNivoAsync(naziv, teren.Ostrva, veze);

            string poruka = backupId is null
                ? $"Nivo '{naziv}' uspešno sačuvan u Redis i Neo4j!"
                : $"Nivo '{naziv}' je sačuvan. Prethodna verzija je arhivirana.";
            return Ok(new { poruka, data = podaci, backupId });
        }

        [HttpPost("undo")]
        public async Task<IActionResult> Undo([FromBody] GridRequestDto request)
        {
            var trenutno = new PodaciGrida
            {
                Sirina = request.Sirina,
                Visina = request.Visina,
                GridBitMemorija = request.GridBitMemorija // Već je int[]
            };

            var prethodno = await _redisService.PopUndoAsync(request.IstorijaId, trenutno);
            if (prethodno == null) return BadRequest(new { poruka = "Nema više koraka za Undo!" });
            return Ok(AnalizirajGrid(prethodno));
        }

        [HttpPost("redo")]
        public async Task<IActionResult> Redo([FromBody] GridRequestDto request)
        {
            var trenutno = new PodaciGrida
            {
                Sirina = request.Sirina,
                Visina = request.Visina,
                GridBitMemorija = request.GridBitMemorija // Već je int[]
            };

            var sledece = await _redisService.PopRedoAsync(request.IstorijaId, trenutno);
            if (sledece == null) return BadRequest(new { poruka = "Nema više koraka za Redo!" });

            return Ok(AnalizirajGrid(sledece));
        }

        [HttpPost("istorija/ocisti")]
        public async Task<IActionResult> OcistiIstoriju([FromQuery] string istorijaId)
        {
            await _redisService.OcistiIstorijuAsync(istorijaId);
            return NoContent();
        }

        [HttpGet("ucitaj/{naziv}")]
        public async Task<IActionResult> UcitajNivo(string naziv)
        {
            var data = await _redisService.UcitajNivoAsync(naziv);
            if (data == null) return NotFound($"Nivo '{naziv}' nije pronađen!");
            return Ok(data);
        }

        [HttpGet("nivoi")]
        public async Task<IActionResult> UcitajNaziveNivoa([FromQuery] string pretraga = "")
        {
            return Ok(await _redisService.UcitajNaziveNivoaAsync(pretraga));
        }

        [HttpGet("backup")]
        public async Task<IActionResult> UcitajNivoBackupove()
        {
            return Ok(await _redisService.UcitajNivoBackupoveAsync());
        }

        [HttpGet("backup/{id}")]
        public async Task<IActionResult> UcitajNivoBackup(string id)
        {
            var backup = await _redisService.UcitajNivoBackupAsync(id);
            return backup is null ? NotFound(new { poruka = "Rezervna kopija nije pronađena." }) : Ok(backup);
        }

        [HttpPost("backup/{id}/kopija")]
        public async Task<IActionResult> SacuvajKopijuBackupa(
            string id,
            [FromBody] SacuvajKopijuBackupaRequest request)
        {
            string naziv = request.Naziv?.Trim() ?? string.Empty;
            if (naziv.Length is < 1 or > 60)
            {
                return BadRequest(new { poruka = "Naziv nivoa mora imati između 1 i 60 znakova." });
            }

            var backup = await _redisService.SacuvajKopijuBackupaAsync(id, naziv);
            if (backup is null) return NotFound(new { poruka = "Rezervna kopija nije pronađena." });

            await _neo4jService.SnimiGrafZaNivoAsync(
                naziv, backup.Podaci.Ostrva, backup.Podaci.Veze);
            await _redisService.OdbaciNivoBackupAsync(id);
            return Ok(new { poruka = $"Kopija rezervne verzije je sačuvana kao nivo '{naziv}'.", data = backup.Podaci });
        }

        [HttpDelete("backup/{id}")]
        public async Task<IActionResult> OdbaciNivoBackup(string id)
        {
            if (!await _redisService.OdbaciNivoBackupAsync(id))
            {
                return NotFound(new { poruka = "Rezervna kopija nije pronađena." });
            }
            return NoContent();
        }

        [HttpDelete("nivoi/{naziv}")]
        public async Task<IActionResult> ObrisiNivo(string naziv)
        {
            if (!await _redisService.ObrisiNivoAsync(naziv))
            {
                return NotFound(new { poruka = $"Nivo '{naziv}' nije pronađen." });
            }

            await _neo4jService.ObrisiGrafZaNivoAsync(naziv);
            return NoContent();
        }

        [HttpGet("delovi")]
        public async Task<IActionResult> PretraziDelove([FromQuery] string pretraga = "")
        {
            return Ok(await _redisService.PretraziDeloveAsync(pretraga));
        }

        [HttpGet("delovi/skorasnji")]
        public async Task<IActionResult> UcitajSkorasnjeDelove()
        {
            return Ok(await _redisService.UcitajSkorasnjeDeloveAsync());
        }

        [HttpPost("delovi")]
        public async Task<IActionResult> SacuvajDeo([FromBody] DeoTerenaDto deo)
        {
            if (deo.Naziv is null)
            {
                return BadRequest(new { poruka = "Unesite naziv dela." });
            }
            deo.Naziv = deo.Naziv.Trim();
            if (deo.Naziv.Length is < 1 or > 60)
            {
                return BadRequest(new { poruka = "Naziv dela mora imati između 1 i 60 znakova." });
            }
            if (deo.Sirina is < 4 or > 6 || deo.Visina is < 4 or > 6 ||
                deo.GridBitMemorija is null ||
                deo.GridBitMemorija.Length != deo.Sirina * deo.Visina ||
                deo.GridBitMemorija.Any(stanje => stanje is < 0 or > 3))
            {
                return BadRequest(new { poruka = "Deo mora biti grid veličine 4×4 do 6×6 sa ispravnim stanjima ćelija." });
            }

            await _redisService.SacuvajDeoAsync(deo);
            return Ok(new { poruka = $"Deo '{deo.Naziv}' je sačuvan.", deo });
        }

        [HttpPost("delovi/{naziv}/koriscen")]
        public async Task<IActionResult> ZabeleziKoriscenjeDela(string naziv)
        {
            if (!await _redisService.ZabeleziKoriscenjeDelaAsync(naziv))
            {
                return NotFound(new { poruka = $"Deo '{naziv}' nije pronađen." });
            }
            return NoContent();
        }

        [HttpGet("analiza/{naziv}")]
        public async Task<IActionResult> Analiziraj(string naziv)
        {
            var putanja = await _neo4jService.PronadjiHamiltonovPutAsync(naziv);
            return Ok(new { uspesno = putanja.Count > 0, putanja });
        }

        [HttpGet("analiza/{naziv}/ciklusi")]
        public async Task<IActionResult> PronadjiCikluse(
            string naziv,
            [FromQuery, Range(3, 625)] int duzina,
            [FromQuery, Range(1, 20)] int limit = 10,
            CancellationToken cancellationToken = default)
        {
            var rezultat = await _neo4jService.PronadjiCikluseAsync(naziv, duzina, limit, cancellationToken);
            return Ok(rezultat);
        }

        [HttpGet("analiza/{naziv}/ostrva")]
        public async Task<IActionResult> UcitajIdOstrva(
            string naziv,
            CancellationToken cancellationToken)
        {
            var rezultat = await _neo4jService.UcitajIdOstrvaAsync(naziv, cancellationToken);
            return Ok(rezultat);
        }

        [HttpGet("analiza/{naziv}/najkraci-put")]
        public async Task<IActionResult> PronadjiNajkraciPut(
            string naziv,
            [FromQuery, Range(1, 625)] int od,
            [FromQuery, Range(1, 625)] int doOstrva,
            [FromQuery, Range(0, 624)] int? maxKoraka,
            CancellationToken cancellationToken = default)
        {
            var rezultat = await _neo4jService.PronadjiNajkraciPutAsync(
                naziv, od, doOstrva, maxKoraka, cancellationToken);
            return Ok(rezultat);
        }

        [HttpGet("analiza/{naziv}/komponente")]
        public async Task<IActionResult> PronadjiPovezaneKomponente(
            string naziv,
            CancellationToken cancellationToken)
        {
            var rezultat = await _neo4jService.PronadjiPovezaneKomponenteAsync(naziv, cancellationToken);
            return Ok(rezultat);
        }

        [HttpGet("analiza/{naziv}/najveci-stepen")]
        public async Task<IActionResult> PronadjiNajveciStepen(
            string naziv,
            CancellationToken cancellationToken)
        {
            var rezultat = await _neo4jService.PronadjiNajveciStepenAsync(naziv, cancellationToken);
            return Ok(rezultat);
        }
        [HttpGet("analiza/{nazivNivoa}/dostiznost")]
        public async Task<ActionResult<ReachabilityByLevelsResponse>> DostiznostPoNivoima(
            string nazivNivoa,
            [FromQuery] int od,
            [FromQuery] int maxKoraka = 3,
            CancellationToken cancellationToken = default)
        {
            var rezultat = await _neo4jService.PronadjiDostiznostPoNivoimaAsync(
                nazivNivoa, od, maxKoraka, cancellationToken);
            return Ok(rezultat);
        }
        private static PodaciGrida AnalizirajGrid(PodaciGrida podaci)
        {
            var teren = new Teren(podaci.Sirina, podaci.Visina, podaci.ToByteArray());
            teren.DetektujOstrva();
            podaci.Ostrva = teren.Ostrva;
            podaci.Veze = teren.PronadjiVezeMostova();
            return podaci;
        }
    }
}