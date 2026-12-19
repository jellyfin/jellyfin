namespace Jellyfin.Scanner.Tests.PluginCompat;

/// <summary>
/// Shortened responses of the services that the bundled providers use.
/// </summary>
internal static class OnlineResponses
{
    public const string ArtistId = "a74b1b7f-71a5-4011-9441-d0b5e4122711";
    public const string ReleaseId = "52709206-8816-3c12-9ff6-f957f2f1eecf";
    public const string ReleaseGroupId = "b1392450-e666-3926-a536-22c65f834433";

    private const string TmdbImages = """
        "images": {
          "posters": [{ "file_path": "/poster.jpg", "width": 2000, "height": 3000, "iso_639_1": "en", "vote_average": 5, "vote_count": 3 }],
          "backdrops": [{ "file_path": "/backdrop.jpg", "width": 3840, "height": 2160, "iso_639_1": null, "vote_average": 5, "vote_count": 3 }],
          "logos": [{ "file_path": "/logo.png", "width": 800, "height": 300, "iso_639_1": "en", "vote_average": 5, "vote_count": 3 }],
          "stills": [{ "file_path": "/still.jpg", "width": 1920, "height": 1080, "iso_639_1": null, "vote_average": 5, "vote_count": 3 }],
          "profiles": [{ "file_path": "/profile.jpg", "width": 1000, "height": 1500, "iso_639_1": null, "vote_average": 5, "vote_count": 3 }]
        }
        """;

    public static StubWebServer CreateServer()
    {
        var server = new StubWebServer();
        AddTmdb(server);
        AddOmdb(server);
        AddMusicBrainz(server);
        AddAudioDb(server);
        return server;
    }

    private static void AddTmdb(StubWebServer server)
    {
        const string Api = "api.themoviedb.org/3/";
        server.Add(Api + "configuration", """
            {
              "images": {
                "base_url": "http://image.tmdb.org/t/p/",
                "secure_base_url": "https://image.tmdb.org/t/p/",
                "poster_sizes": ["w500", "original"],
                "backdrop_sizes": ["w780", "original"],
                "logo_sizes": ["w500", "original"],
                "profile_sizes": ["h632", "original"],
                "still_sizes": ["w300", "original"]
              }
            }
            """);
        server.Add(Api + "search/movie", """{ "page": 1, "total_pages": 1, "total_results": 1, "results": [{ "id": 27205, "title": "Inception", "original_title": "Inception", "release_date": "2010-07-15" }] }""", "query=Inception");
        server.Add(
            Api + "movie/27205",
            $$"""
            {
              "id": 27205, "imdb_id": "tt1375666", "title": "Inception", "original_title": "Inception", "tagline": "Your mind is the scene of the crime.",
              "overview": "Overview from TMDb.", "release_date": "2010-07-15", "vote_average": 8.4,
              "genres": [{ "id": 28, "name": "Action" }, { "id": 878, "name": "Science Fiction" }],
              "production_companies": [{ "id": 923, "name": "Legendary Pictures" }],
              "production_countries": [{ "iso_3166_1": "US", "name": "United States of America" }],
              "release_dates": { "results": [{ "iso_3166_1": "US", "release_dates": [{ "certification": "PG-13", "type": 3, "release_date": "2010-07-16T00:00:00.000Z" }] }] },
              "credits": {
                "cast": [{ "id": 6193, "name": "Leonardo DiCaprio", "character": "Dom Cobb", "order": 0, "profile_path": "/profile.jpg" }],
                "crew": [{ "id": 525, "name": "Christopher Nolan", "job": "Director", "department": "Directing" }]
              },
              {{TmdbImages}}
            }
            """);
        server.Add(Api + "search/tv", """{ "page": 1, "total_pages": 1, "total_results": 1, "results": [{ "id": 1396, "name": "Breaking Bad", "original_name": "Breaking Bad", "first_air_date": "2008-01-20" }] }""", "query=Breaking Bad");
        server.Add(
            Api + "tv/1396",
            $$"""
            {
              "id": 1396, "name": "Breaking Bad", "original_name": "Breaking Bad", "overview": "Series overview from TMDb.", "status": "Ended",
              "first_air_date": "2008-01-20", "last_air_date": "2013-09-29", "vote_average": 8.9, "episode_run_time": [45],
              "genres": [{ "id": 18, "name": "Drama" }], "networks": [{ "id": 174, "name": "AMC" }],
              "external_ids": { "imdb_id": "tt0903747", "tvdb_id": 81189 },
              "aggregate_credits": { "cast": [{ "id": 17419, "name": "Bryan Cranston", "order": 0, "roles": [{ "character": "Walter White", "episode_count": 62 }] }], "crew": [] },
              "credits": { "cast": [{ "id": 17419, "name": "Bryan Cranston", "character": "Walter White", "order": 0 }], "crew": [] },
              {{TmdbImages}}
            }
            """);
        server.Add(
            Api + "tv/1396/season/1",
            $$"""
            {
              "id": 3572, "name": "Season 1", "overview": "Season overview from TMDb.", "air_date": "2008-01-20", "season_number": 1, "episodes": [],
              "external_ids": { "tvdb_id": 30272 }, "credits": { "cast": [], "crew": [] },
              {{TmdbImages}}
            }
            """);
        server.Add(
            Api + "tv/1396/season/1/episode/2",
            $$"""
            {
              "id": 62086, "name": "Cat's in the Bag...", "overview": "Episode overview from TMDb.", "air_date": "2008-01-27", "season_number": 1, "episode_number": 2,
              "vote_average": 8.1, "external_ids": { "imdb_id": "tt1054724" },
              "credits": { "cast": [{ "id": 17419, "name": "Bryan Cranston", "character": "Walter White", "order": 0 }], "crew": [], "guest_stars": [] },
              {{TmdbImages}}
            }
            """);
        server.Add(Api + "search/person", """{ "page": 1, "total_pages": 1, "total_results": 1, "results": [{ "id": 6193, "name": "Leonardo DiCaprio" }] }""", "query=Leonardo DiCaprio");
        server.Add(
            Api + "person/6193",
            $$"""
            {
              "id": 6193, "imdb_id": "nm0000138", "name": "Leonardo DiCaprio", "biography": "Biography from TMDb.", "birthday": "1974-11-11", "place_of_birth": "Los Angeles",
              {{TmdbImages}}
            }
            """);
        server.Add(Api + "search/collection", """{ "page": 1, "total_pages": 1, "total_results": 1, "results": [{ "id": 263, "name": "The Dark Knight Collection" }] }""", "query=The Dark Knight");
        server.Add(
            Api + "collection/263",
            $$"""
            {
              "id": 263, "name": "The Dark Knight Collection", "overview": "Collection overview from TMDb.", "parts": [],
              {{TmdbImages}}
            }
            """);
    }

    private static void AddOmdb(StubWebServer server)
    {
        server.Add(
            "www.omdbapi.com",
            """
            {
              "Title": "Breaking Bad", "Season": "1", "totalSeasons": "5", "Response": "True",
              "Episodes": [
                { "Title": "Pilot", "Released": "2008-01-20", "Episode": "1", "imdbRating": "9.0", "imdbID": "tt0959621" },
                { "Title": "Cat's in the Bag...", "Released": "2008-01-27", "Episode": "2", "imdbRating": "8.6", "imdbID": "tt1054724", "Plot": "Episode plot from OMDb." }
              ]
            }
            """,
            "i=tt0903747&season=1");
        server.Add(
            "www.omdbapi.com",
            """
            {
              "Title": "Breaking Bad", "Year": "2008–2013", "Rated": "TV-MA", "Genre": "Crime, Drama", "Plot": "Series plot from OMDb.", "Poster": "https://images.example/series.jpg",
              "Ratings": [{ "Source": "Rotten Tomatoes", "Value": "96%" }], "imdbRating": "9.5", "imdbID": "tt0903747", "Type": "series", "Response": "True"
            }
            """,
            "i=tt0903747");
        server.Add(
            "www.omdbapi.com",
            """{ "Title": "Cat's in the Bag...", "Year": "2008", "Poster": "https://images.example/episode.jpg", "imdbID": "tt1054724", "Type": "episode", "Response": "True" }""",
            "i=tt1054724");
        server.Add(
            "www.omdbapi.com",
            """
            {
              "Title": "Inception", "Year": "2010", "Rated": "PG-13", "Genre": "Action, Adventure", "Plot": "Plot from OMDb.", "Poster": "https://images.example/movie.jpg",
              "Ratings": [{ "Source": "Rotten Tomatoes", "Value": "87%" }], "imdbRating": "8.8", "imdbID": "tt1375666", "Type": "movie", "Response": "True"
            }
            """,
            "i=tt1375666");
    }

    private static void AddMusicBrainz(StubWebServer server)
    {
        const string Api = "musicbrainz.org/ws/2/";
        const string Artist = $$"""{ "id": "{{ArtistId}}", "name": "Radiohead", "sort-name": "Radiohead" }""";
        server.Add(Api + "artist", $$"""{ "created": "2024-01-01T00:00:00.000Z", "count": 1, "offset": 0, "artists": [{ "id": "{{ArtistId}}", "score": 100, "name": "Radiohead", "sort-name": "Radiohead" }] }""", "\"Radiohead\"");
        server.Add(
            Api + "artist/" + ArtistId,
            $$"""
            {
              "id": "{{ArtistId}}", "name": "Radiohead", "sort-name": "Radiohead", "country": "GB",
              "life-span": { "begin": "1991", "end": null, "ended": false },
              "genres": [{ "id": "ceeaa283-5d7b-4202-8d1d-e25d116b2a18", "name": "alternative rock", "count": 30, "disambiguation": "" }],
              "tags": [{ "name": "british", "count": 9 }]
            }
            """);
        server.Add(
            Api + "release",
            $$"""
            {
              "created": "2024-01-01T00:00:00.000Z", "count": 1, "offset": 0,
              "releases": [{ "id": "{{ReleaseId}}", "score": 100, "title": "OK Computer", "release-group": { "id": "{{ReleaseGroupId}}", "title": "OK Computer" } }]
            }
            """,
            "\"OK Computer\"");
        server.Add(
            Api + "release/" + ReleaseId,
            $$"""
            {
              "id": "{{ReleaseId}}", "title": "OK Computer", "date": "1997-06-16",
              "artist-credit": [{ "name": "Radiohead", "joinphrase": "", "artist": {{Artist}} }],
              "label-info": [{ "catalog-number": "CDNODATA 02", "label": { "id": "df7d1c7f-ef95-425f-8eef-445b3d7bcbd9", "name": "Parlophone", "sort-name": "Parlophone" } }],
              "release-group": { "id": "{{ReleaseGroupId}}", "title": "OK Computer" }
            }
            """);
        server.Add(
            Api + "release-group/" + ReleaseGroupId,
            $$"""
            {
              "id": "{{ReleaseGroupId}}", "title": "OK Computer", "first-release-date": "1997-05-21",
              "artist-credit": [{ "name": "Radiohead", "joinphrase": "", "artist": {{Artist}} }],
              "genres": [{ "id": "ceeaa283-5d7b-4202-8d1d-e25d116b2a18", "name": "alternative rock", "count": 20, "disambiguation": "" }],
              "tags": [{ "name": "1997", "count": 4 }]
            }
            """);
    }

    private static void AddAudioDb(StubWebServer server)
    {
        const string Api = "www.theaudiodb.com/api/v1/json/195003/";
        server.Add(
            Api + "artist-mb.php",
            $$"""
            {
              "artists": [{
                "idArtist": "111239", "strArtist": "Radiohead", "strGenre": "Rock", "intFormedYear": "1991", "strWebsite": "www.radiohead.com", "strBiographyEN": "Biography from TheAudioDB.",
                "strMusicBrainzID": "{{ArtistId}}", "strArtistThumb": "https://images.example/artist.jpg", "strArtistLogo": "https://images.example/artist-logo.png"
              }]
            }
            """,
            "i=" + ArtistId);
        server.Add(
            Api + "album-mb.php",
            $$"""
            {
              "album": [{
                "idAlbum": "2110231", "idArtist": "111239", "strAlbum": "OK Computer", "strArtist": "Radiohead", "intYearReleased": "1997", "strGenre": "Rock",
                "strDescriptionEN": "Description from TheAudioDB.", "strMusicBrainzID": "{{ReleaseGroupId}}", "strMusicBrainzArtistID": "{{ArtistId}}",
                "strAlbumThumb": "https://images.example/album.jpg"
              }]
            }
            """,
            "i=" + ReleaseGroupId);
    }
}
