CREATE TABLE referral_files(
 id INTEGER PRIMARY KEY,
 referral INTEGER NOT NULL REFERENCES operations,
 author INTEGER NOT NULL REFERENCES users,
 content TEXT NOT NULL,
 created TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX attached_files ON referral_files(referral);
