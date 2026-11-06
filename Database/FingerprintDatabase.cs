using System;
using System.Collections.Generic;
using System.Text;
using AudioMatcher.Hashing;
using Microsoft.Data.Sqlite;

namespace AudioMatcher.Database
{
    // Class to handle storage of audio fingerprints using a lightweight SQLite db.

    internal class FingerprintDatabase
    {

        // Connection string defines a file to store data. Gets created in the project folder
        private string _connectionString = "Data Source=audiomatcher.db";

        public FingerprintDatabase()
        {
            // Required tables are set upo when app is started
            InitializeDatabase();
        }

        // Sets up the db schema. "using" statements are used everywhere to safely open and close connection
        private void InitializeDatabase()
        {
            using (var connection = new SqliteConnection(_connectionString))
            {
                connection.Open();

                // Table that stores distinct songs. Creates ID which'd be connected to fingerprints rather than a string for song name.
                string createSongs = @"
                    CREATE TABLE IF NOT EXISTS Songs (
                        SongID INTEGER PRIMARY KEY AUTOINCREMENT,
                        SongName TEXT UNIQUE
                    );";

                using (var cmd = new SqliteCommand(createSongs, connection))
                {
                    cmd.ExecuteNonQuery();
                }

                // Table that stores comb hashes, where each hash is linked to a unique SongID (foreign key), also tracks the exact frame
                string createFingerprints = @"
                    CREATE TABLE IF NOT EXISTS Fingerprints (
                        Hash TEXT,
                        SongID INTEGER,
                        AbsoluteTimeFrame INTEGER,
                        FOREIGN KEY(SongID) REFERENCES Songs(SongID)
                    );";

                using (var cmd = new SqliteCommand(createFingerprints, connection))
                {
                    cmd.ExecuteNonQuery();
                }

                // Create an index on the column of hashes for faster lookup times instead of scanning rows 1 by 1
                string createIndex = "CREATE INDEX IF NOT EXISTS idx_hash ON Fingerprints(Hash);";

                using (var cmd = new SqliteCommand(createIndex, connection))
                {
                    cmd.ExecuteNonQuery();
                }
            }
        }

        // Method to add a new song and the fingerprints it generated to the db
        public void AddTrack(string songName, List<Fingerprint> fingerprints)
        {
            using (var connection = new SqliteConnection(_connectionString))
            {
                connection.Open();

                // Variable to holt primary key (is long because apparently SQLite uses 64-bit for IDs). Is '-1' which is invalid to prevent errors if query fails
                long songId = -1;

                // Try to insert a song name, insert or ignore means that song is inserted only if it's not already in db (SongName is unique)
                string insertSong = "INSERT OR IGNORE INTO Songs (SongName) VALUES (@name);";
                using (var cmd = new SqliteCommand(insertSong, connection))
                {
                    cmd.Parameters.AddWithValue("@name", songName);
                    cmd.ExecuteNonQuery();
                }

                // Command to retrieve a SongID for this track
                string getSongId = "SELECT SongID FROM Songs WHERE SongName = @name;";
                using (var cmd = new SqliteCommand(getSongId, connection))
                {
                    cmd.Parameters.AddWithValue("@name", songName);
                    songId = (long)cmd.ExecuteScalar(); // This function returns the first columnd of the first row (the IDs)
                }

                // Insert the large amount of fingerprints. A transaction is used to make a single transaction of the many lines,
                // so tthat SQLite can write data as a bulk and not for every single line seperately
                using (var transaction = connection.BeginTransaction())
                {
                    string insertHash = "INSERT INTO Fingerprints (Hash, SongID, AbsoluteTimeFrame) VALUES (@hash, @songId, @timeFrame);";
                    using (var cmd = new SqliteCommand(insertHash, connection, transaction))
                    {
                        // Parameters we're saving
                        cmd.Parameters.Add("@hash", SqliteType.Text);
                        cmd.Parameters.Add("@songId", SqliteType.Integer);
                        cmd.Parameters.Add("@timeFrame", SqliteType.Integer);

                        foreach (Fingerprint f in fingerprints)
                        {
                            // Assign values for current fingerprint and execute query.
                            cmd.Parameters["@hash"].Value = f.Hash;
                            cmd.Parameters["@songId"].Value = songId;
                            cmd.Parameters["@timeFrame"].Value = f.AnchorTimeFrame;
                            cmd.ExecuteNonQuery();
                        }
                    }
                    // 'Commit' everything at once 
                    transaction.Commit();
                }
            }
        }

        // Method to query db and find occurences of a specific hash. Gets called by TrackMatcher when recording live audio
        public List<SongOccurence> GetOccurences(string hash)
        {
            List<SongOccurence> results = new List<SongOccurence>();

            using (var connection = new SqliteConnection(_connectionString))
            {
                connection.Open();

                // Query connects Fingerprints table with Songs table  to retrieve songname and timeframe,
                // which TrackMatcher needs to make a scoring matrix (to find best match)
                string query = @"
                    SELECT s.SongName, f.AbsoluteTimeFrame 
                    FROM Fingerprints f
                    JOIN Songs s ON f.SongID = s.SongID
                    WHERE f.Hash = @hash;";

                using (var cmd = new SqliteCommand(query, connection))
                {
                    cmd.Parameters.AddWithValue("@hash", hash);

                    using (var reader = cmd.ExecuteReader())
                    {
                        // Goes through all matched rows returned by db
                        while (reader.Read())
                        {
                            // The 0 column is SongName (string) and 1 column is AbsoluteTimeFrame (int)
                            string name = reader.GetString(0);
                            int timeFrame = reader.GetInt32(1);
                            // Input into a SongOccurence struct where it uses name and timeframe.
                            results.Add(new SongOccurence(name, timeFrame));
                        }
                    }
                }
            }

            // If not match is found return null
            return results.Count > 0 ? results : null;
        }
    }
}
