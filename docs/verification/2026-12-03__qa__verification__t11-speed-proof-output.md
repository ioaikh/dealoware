# T11 speed proof: the tool's output

This is a local proof, for one caller at a time, on one machine. The hosted check at this size joins the load test of the growth step that reaches it (HLS X6); the peak with many callers at once is the load test's.

## 1. The data (spec §13.3, T11-47)

| What | Value |
|------|-------|
| Tool commit | b83210f9721ee35bfce124094258c7e5ab9a573b |
| Seed | 20261129 |
| Word lists (SHA-256) | 9c613c8a68d5bf8f5a9ea112d981d0cb6a52d52bdcb83451e819ee72faedca47 |
| Listings asked for | 10,000,000 |
| Rows written | In the order of their creation times, one stream a table |
| Order on disk: correlation of creation time with the rows' place (1 is the same order) | 1.0000 |
| Rows that PostgreSQL put after a newer one (free space of an earlier page) | 49,210 |
| Catalog after the fill matches the migration | yes |

| Table | Rows |
|-------|------|
| Artifacts | 10,000,000 |
| SubjectEntities | 10,998,718 |
| EntityProperties | 33,001,230 |
| ArtifactValues | 7,996,085 |
| TimePeriods | 2,997,819 |

| Status | Listings | Share |
|--------|----------|-------|
| Active | 7,999,841 | 79.998% |
| Completed | 499,964 | 5.000% |
| Paused | 499,937 | 4.999% |
| Removed | 499,579 | 4.996% |
| Reserved | 400,408 | 4.004% |
| Held | 100,271 | 1.003% |

| Category | Listings | Share |
|----------|----------|-------|
| goods | 4,997,220 | 49.972% |
| services | 1,498,003 | 14.980% |
| rentals | 1,000,926 | 10.009% |
| other | 1,000,520 | 10.005% |
| vehicles | 1,000,342 | 10.003% |
| property | 502,989 | 5.030% |

| Intent | Listings | Share |
|--------|----------|-------|
| sell | 4,998,778 | 49.988% |
| buy | 2,001,369 | 20.014% |
| offer | 1,000,786 | 10.008% |
| rent | 999,728 | 9.997% |
| exchange | 500,321 | 5.003% |
| lease | 100,298 | 1.003% |
| trade | 100,122 | 1.001% |
| barter | 99,727 | 0.997% |
| swap | 99,500 | 0.995% |
| gift | 99,371 | 0.994% |

| Shape | Count |
|-------|-------|
| listings with a location | 8,501,467 |
| listings with the largest state | 1,005,147 |
| listings with the smallest state | 15,046 |
| listings with the state of M2 | 681,909 |
| different cities | 20,000 |
| different ZIPs | 40,000 |
| different owners | 500,001 |
| listings with two entities | 998,718 |
| listings with no value | 2,503,323 |
| listings with a value in USD | 7,496,677 |
| listings with two values | 499,408 |
| listings with a time period | 2,997,819 |
| listings older than a year | 5,000,000 |
| listings in step (mark equals version) | 10,000,000 |
| values from 10 to 500 USD | 2,123,175 |
| Active listings | 7,999,841 |
| The caller's listings / Active and holding every 10% word | 100 / 100 |
| N9: the three-letter start with the most matches / its Active matches | sel / 4,056,594 |
| N16: `the` alone, as a start of a word / its Active matches | 199,852 |
| Old-only words held by a listing of the last year (must be 0) | 0 |
| 10% words under N18's state and category, shown (must be 0) | 0 |
| N19: `ridden`, share of all listings / held older and newer than a year / shown under category goods, state CA, city Town 2074 (placed; 1 to 50) | 0.997% / 50,079 and 49,665 / 30 (30) |
| N19: `latitude`, share of all listings / held older and newer than a year / shown under category goods, state TX, city Town 16765 (placed; 1 to 50) | 3.004% / 150,083 and 150,299 / 30 (30) |
| N19: `crooked`, share of all listings / held older and newer than a year / shown under category goods, state OH, city Town 13884 (placed; 1 to 50) | 5.009% / 250,847 and 250,096 / 30 (30) |

Every class word, with the Active listings it matches typed as the last word (a start of a word):

| Group | Word | Active matches | Share of Active |
|-------|------|----------------|-----------------|
| share-10 | beside | 787,700 | 9.846% |
| share-10 | literature | 789,038 | 9.863% |
| share-10 | urban | 789,226 | 9.866% |
| share-10 | contact | 787,506 | 9.844% |
| share-10 | mountains | 787,456 | 9.843% |
| share-5 | website | 399,524 | 4.994% |
| share-5 | typically | 399,175 | 4.990% |
| share-5 | enemy | 400,295 | 5.004% |
| share-5 | crowd | 400,910 | 5.011% |
| share-5 | fiction | 400,074 | 5.001% |
| share-2 | audience | 159,522 | 1.994% |
| share-2 | roles | 160,305 | 2.004% |
| share-2 | entry | 159,726 | 1.997% |
| share-2 | materials | 160,313 | 2.004% |
| share-2 | actions | 160,269 | 2.003% |
| share-2 | grace | 160,074 | 2.001% |
| share-2 | streets | 160,126 | 2.002% |
| share-2 | officials | 160,437 | 2.006% |
| share-2 | regions | 160,440 | 2.006% |
| share-2 | soccer | 160,311 | 2.004% |
| share-1 | rooms | 80,090 | 1.001% |
| share-1 | approved | 80,236 | 1.003% |
| share-1 | provincial | 80,070 | 1.001% |
| share-1 | noise | 80,264 | 1.003% |
| share-1 | comic | 79,778 | 0.997% |
| share-1 | treaty | 79,603 | 0.995% |
| share-1 | bachelor | 79,907 | 0.999% |
| share-1 | junction | 80,208 | 1.003% |
| share-1 | pleasure | 79,539 | 0.994% |
| share-1 | familiar | 80,502 | 1.006% |
| share-0.4 | horror | 32,485 | 0.406% |
| share-0.4 | adjacent | 32,369 | 0.405% |
| share-0.4 | truly | 31,916 | 0.399% |
| share-0.4 | purposes | 32,194 | 0.402% |
| share-0.4 | counties | 32,052 | 0.401% |
| share-0.4 | aviation | 32,108 | 0.401% |
| share-0.4 | patient | 32,122 | 0.402% |
| share-0.4 | shouldn | 31,811 | 0.398% |
| share-0.4 | ceiling | 32,138 | 0.402% |
| share-0.4 | laboratory | 31,744 | 0.397% |
| share-0.4 | cavalry | 31,663 | 0.396% |
| share-0.4 | gonna | 31,864 | 0.398% |
| share-0.4 | blade | 32,072 | 0.401% |
| share-0.4 | revolutionary | 31,768 | 0.397% |
| share-0.4 | spiritual | 31,792 | 0.397% |
| share-0.4 | legislature | 31,929 | 0.399% |
| share-0.4 | experimental | 31,869 | 0.398% |
| share-0.4 | triple | 32,118 | 0.401% |
| share-0.4 | absence | 31,846 | 0.398% |
| share-0.4 | sheriff | 32,273 | 0.403% |
| share-0.1 | acoustic | 7,944 | 0.099% |
| share-0.1 | remote | 8,045 | 0.101% |
| share-0.1 | annually | 7,895 | 0.099% |
| share-0.1 | suspended | 8,041 | 0.101% |
| share-0.1 | latest | 8,051 | 0.101% |
| share-0.1 | continental | 8,040 | 0.101% |
| share-0.1 | obtain | 8,001 | 0.100% |
| share-0.1 | pregnant | 8,010 | 0.100% |
| share-0.1 | venue | 7,866 | 0.098% |
| share-0.1 | citizen | 7,949 | 0.099% |
| share-0.1 | tribes | 8,032 | 0.100% |
| share-0.1 | enterprise | 7,963 | 0.100% |
| share-0.1 | trials | 8,030 | 0.100% |
| share-0.1 | sixteen | 8,061 | 0.101% |
| share-0.1 | valuable | 7,922 | 0.099% |
| share-0.1 | cattle | 8,009 | 0.100% |
| share-0.1 | drunk | 7,916 | 0.099% |
| share-0.1 | suitable | 8,047 | 0.101% |
| share-0.1 | outdoor | 7,976 | 0.100% |
| share-0.1 | tanks | 8,217 | 0.103% |
| share-0.001 | knights | 79 | 0.001% |
| share-0.001 | settlers | 65 | 0.001% |
| share-0.001 | skull | 95 | 0.001% |
| share-0.001 | companion | 76 | 0.001% |
| share-0.001 | scout | 92 | 0.001% |
| share-0.001 | honest | 83 | 0.001% |
| share-0.001 | surely | 78 | 0.001% |
| share-0.001 | dispute | 70 | 0.001% |
| share-0.001 | grandson | 67 | 0.001% |
| share-0.001 | partial | 96 | 0.001% |
| share-0.001 | oxygen | 75 | 0.001% |
| share-0.001 | dining | 71 | 0.001% |
| share-0.001 | comparison | 70 | 0.001% |
| share-0.001 | submitted | 86 | 0.001% |
| share-0.001 | scattered | 83 | 0.001% |
| share-0.001 | variable | 79 | 0.001% |
| share-0.001 | diplomatic | 72 | 0.001% |
| share-0.001 | sliding | 69 | 0.001% |
| share-0.001 | readers | 89 | 0.001% |
| share-0.001 | divorce | 85 | 0.001% |
| share-0.001 | server | 77 | 0.001% |
| share-0.001 | suspect | 79 | 0.001% |
| share-0.001 | deemed | 66 | 0.001% |
| share-0.001 | tightened | 80 | 0.001% |
| share-0.001 | civic | 78 | 0.001% |
| share-0.001 | flame | 92 | 0.001% |
| share-0.001 | topic | 78 | 0.001% |
| share-0.001 | sanctuary | 78 | 0.001% |
| share-0.001 | satisfied | 76 | 0.001% |
| share-0.001 | complicated | 80 | 0.001% |
| share-0.001 | commentary | 73 | 0.001% |
| share-0.001 | marathon | 72 | 0.001% |
| share-0.001 | spare | 89 | 0.001% |
| share-0.001 | landmark | 84 | 0.001% |
| share-0.001 | estates | 74 | 0.001% |
| share-0.001 | crops | 90 | 0.001% |
| share-0.001 | uncomfortable | 87 | 0.001% |
| share-0.001 | exterior | 94 | 0.001% |
| share-0.001 | relay | 77 | 0.001% |
| share-0.001 | libraries | 80 | 0.001% |
| share-0.001 | prestigious | 85 | 0.001% |
| share-0.001 | burial | 67 | 0.001% |
| share-0.001 | alley | 79 | 0.001% |
| share-0.001 | nationwide | 87 | 0.001% |
| share-0.001 | nineteenth | 73 | 0.001% |
| share-0.001 | roster | 75 | 0.001% |
| share-0.001 | refuge | 76 | 0.001% |
| share-0.001 | cluster | 103 | 0.001% |
| share-0.001 | provision | 81 | 0.001% |
| share-0.001 | notion | 81 | 0.001% |
| share-0.001 | valid | 86 | 0.001% |
| share-0.001 | suburbs | 97 | 0.001% |
| share-0.001 | teenage | 71 | 0.001% |
| share-0.001 | forgot | 62 | 0.001% |
| share-0.001 | legends | 76 | 0.001% |
| share-0.001 | consequence | 82 | 0.001% |
| share-0.001 | shrine | 87 | 0.001% |
| share-0.001 | relegation | 77 | 0.001% |
| share-0.001 | anthology | 78 | 0.001% |
| share-0.001 | specified | 79 | 0.001% |
| share-0.001 | shining | 79 | 0.001% |
| share-0.001 | incredible | 77 | 0.001% |
| share-0.001 | theorem | 84 | 0.001% |
| share-0.001 | vicinity | 81 | 0.001% |
| share-0.001 | cigarette | 101 | 0.001% |
| share-0.001 | strategies | 78 | 0.001% |
| share-0.001 | jealous | 81 | 0.001% |
| share-0.001 | collector | 62 | 0.001% |
| share-0.001 | proclaimed | 87 | 0.001% |
| share-0.001 | beard | 67 | 0.001% |
| share-0.001 | gentleman | 77 | 0.001% |
| share-0.001 | frustrated | 77 | 0.001% |
| share-0.001 | trembling | 68 | 0.001% |
| share-0.001 | acclaimed | 74 | 0.001% |
| share-0.001 | wizard | 78 | 0.001% |
| share-0.001 | embarrassed | 93 | 0.001% |
| share-0.001 | machinery | 83 | 0.001% |
| share-0.001 | mistress | 81 | 0.001% |
| share-0.001 | bullets | 85 | 0.001% |
| share-0.001 | dishes | 80 | 0.001% |
| share-0.001 | consensus | 85 | 0.001% |
| share-0.001 | manuscripts | 81 | 0.001% |
| share-0.001 | payments | 76 | 0.001% |
| share-0.001 | reliable | 75 | 0.001% |
| share-0.001 | keeper | 73 | 0.001% |
| share-0.001 | presumably | 74 | 0.001% |
| share-0.001 | synthesis | 81 | 0.001% |
| share-0.001 | ambulance | 70 | 0.001% |
| share-0.001 | rectangular | 80 | 0.001% |
| share-0.001 | complaints | 80 | 0.001% |
| share-0.001 | deserved | 88 | 0.001% |
| share-0.001 | vacation | 83 | 0.001% |
| share-0.001 | talented | 78 | 0.001% |
| share-0.001 | seventy | 89 | 0.001% |
| share-0.001 | subfamily | 77 | 0.001% |
| share-0.001 | fruits | 75 | 0.001% |
| share-0.001 | stance | 74 | 0.001% |
| share-0.001 | woodland | 60 | 0.001% |
| share-0.001 | momentum | 71 | 0.001% |
| share-0.001 | commercially | 80 | 0.001% |
| share-0.001 | reluctantly | 94 | 0.001% |
| share-0.001 | subtle | 99 | 0.001% |
| share-0.001 | specimen | 72 | 0.001% |
| share-0.001 | fathers | 63 | 0.001% |
| share-0.001 | shark | 76 | 0.001% |
| share-0.001 | anticipated | 85 | 0.001% |
| share-0.001 | alike | 73 | 0.001% |
| share-0.001 | legitimate | 73 | 0.001% |
| share-0.001 | unveiled | 88 | 0.001% |
| share-0.001 | underwater | 81 | 0.001% |
| share-0.001 | prizes | 77 | 0.001% |
| share-0.001 | poker | 86 | 0.001% |
| share-0.001 | precision | 85 | 0.001% |
| share-0.001 | sweep | 75 | 0.001% |
| share-0.001 | sailor | 81 | 0.001% |
| share-0.001 | dairy | 84 | 0.001% |
| share-0.001 | sympathy | 77 | 0.001% |
| share-0.001 | villagers | 84 | 0.001% |
| share-0.001 | cubic | 79 | 0.001% |
| share-0.001 | deputies | 73 | 0.001% |
| share-0.001 | disability | 87 | 0.001% |
| share-0.001 | sidewalk | 75 | 0.001% |
| share-0.001 | sting | 83 | 0.001% |
| share-0.001 | pretending | 71 | 0.001% |
| share-0.001 | stint | 71 | 0.001% |
| share-0.001 | wrists | 70 | 0.001% |
| share-0.001 | prophet | 71 | 0.001% |
| share-0.001 | monetary | 79 | 0.001% |
| share-0.001 | winters | 74 | 0.001% |
| share-0.001 | saddle | 78 | 0.001% |
| share-0.001 | ecclesiastical | 89 | 0.001% |
| share-0.001 | champagne | 98 | 0.001% |
| share-0.001 | biting | 91 | 0.001% |
| share-0.001 | commissioners | 84 | 0.001% |
| share-0.001 | pageant | 77 | 0.001% |
| share-0.001 | awesome | 68 | 0.001% |
| share-0.001 | spray | 82 | 0.001% |
| share-0.001 | breakdown | 84 | 0.001% |
| share-0.001 | freshwater | 86 | 0.001% |
| share-0.001 | tones | 62 | 0.001% |
| share-0.001 | autonomy | 70 | 0.001% |
| share-0.001 | scare | 78 | 0.001% |
| share-0.001 | competitor | 88 | 0.001% |
| share-0.001 | logistics | 83 | 0.001% |
| share-0.001 | dusty | 91 | 0.001% |
| share-0.001 | drowned | 77 | 0.001% |
| share-0.001 | retrieve | 78 | 0.001% |
| share-0.001 | fraction | 88 | 0.001% |
| share-0.001 | quarry | 73 | 0.001% |
| share-0.001 | midst | 76 | 0.001% |
| share-0.001 | sufficiently | 85 | 0.001% |
| share-0.001 | medalist | 83 | 0.001% |
| share-0.001 | ancestor | 84 | 0.001% |
| share-0.001 | garnered | 96 | 0.001% |
| share-0.001 | folklore | 68 | 0.001% |
| share-0.001 | uncommon | 96 | 0.001% |
| share-0.001 | forewings | 69 | 0.001% |
| share-0.001 | mollusk | 93 | 0.001% |
| share-0.001 | tires | 87 | 0.001% |
| share-0.001 | helpless | 69 | 0.001% |
| share-0.001 | farewell | 72 | 0.001% |
| share-0.001 | patrons | 68 | 0.001% |
| share-0.001 | stripes | 53 | 0.001% |
| share-0.001 | fraternity | 76 | 0.001% |
| share-0.001 | miniseries | 76 | 0.001% |
| share-0.001 | counterpart | 85 | 0.001% |
| share-0.001 | suppressed | 82 | 0.001% |
| share-0.001 | profound | 74 | 0.001% |
| share-0.001 | attitudes | 68 | 0.001% |
| share-0.001 | mattered | 109 | 0.001% |
| share-0.001 | sensors | 74 | 0.001% |
| share-0.001 | vicious | 76 | 0.001% |
| share-0.001 | caucus | 77 | 0.001% |
| share-0.001 | gymnastics | 99 | 0.001% |
| share-0.001 | downward | 68 | 0.001% |
| share-0.001 | inferior | 70 | 0.001% |
| share-0.001 | reorganized | 78 | 0.001% |
| share-0.001 | prosperity | 75 | 0.001% |
| share-0.001 | unnecessary | 82 | 0.001% |
| share-0.001 | partisan | 88 | 0.001% |
| share-0.001 | pagan | 81 | 0.001% |
| share-0.001 | exports | 77 | 0.001% |
| share-0.001 | updates | 72 | 0.001% |
| share-0.001 | bluff | 77 | 0.001% |
| share-0.001 | baritone | 76 | 0.001% |
| share-0.001 | podium | 85 | 0.001% |
| share-0.001 | crushing | 85 | 0.001% |
| share-0.001 | inscribed | 73 | 0.001% |
| share-0.001 | courtesy | 81 | 0.001% |
| share-0.001 | manners | 57 | 0.001% |
| share-0.001 | solidarity | 87 | 0.001% |
| share-0.001 | wines | 88 | 0.001% |
| share-0.001 | aluminium | 83 | 0.001% |
| share-0.001 | accumulated | 76 | 0.001% |
| share-0.001 | devised | 73 | 0.001% |
| share-0.001 | mankind | 70 | 0.001% |
| share-0.001 | kidnapping | 70 | 0.001% |
| share-0.001 | endowment | 69 | 0.001% |
| share-0.001 | reproductive | 82 | 0.001% |
| share-0.001 | horsepower | 85 | 0.001% |
| old-only | unwilling | 80,265 | 1.003% |
| old-only | torso | 239,170 | 2.990% |
| old-only | banana | 399,280 | 4.991% |
| few-under-filter | ridden | 79,858 | 0.998% |
| few-under-filter | latitude | 239,905 | 2.999% |
| few-under-filter | crooked | 400,860 | 5.011% |
| in-no-listing | adverse | 0 | 0.000% |
| share-50 | sell | 4,013,655 | 50.172% |

## 2. The machine (spec §13.4)

| What | Value |
|------|-------|
| Processor | 12th Gen Intel(R) Core(TM) i9-12900H, 20 logical processors |
| Memory | 65,235 MB |
| Operating system | Microsoft Windows 10.0.26300 |
| Disk | Samsung SSD 980 PRO 2TB, SSD, NVMe, 1863 GB; Samsung SSD 980 PRO 2TB, SSD, NVMe, 1863 GB |
| Disk read after the cache was emptied (a direct read of the listing table's first file) | 536870912 bytes (537 MB, 512 MiB) copied, 0.506745 s, 1.1 GB/s |
| Container: image | postgres:16 |
| Container: processors | 2 |
| Container: memory bytes | 4294967296 |
| Container: memory and swap bytes | 4294967296 |
| Container: shared memory bytes | 1073741824 |
| Container: data | volume dealoware-speed-proof-data |
| Shared memory in the container | 1.0G (shm) |
| How the cache was emptied | docker stop; 'sync; echo 3 > /proc/sys/vm/drop_caches' in a privileged container on Docker's Linux machine; docker start |
| Engine commit | b83210f9721ee35bfce124094258c7e5ab9a573b |
| The engine's search settings (spec §10.2) | 3 places, work_mem 32 MB (Search__Places=3, Search__WorkMemMegabytes=32) |
| PostgreSQL | PostgreSQL 16.15 (Debian 16.15-1.pgdg13+2) on x86_64-pc-linux-gnu, compiled by gcc (Debian 14.2.0-19) 14.2.0, 64-bit |

| PostgreSQL setting | Value |
|--------------------|-------|
| autovacuum | on (source: default) |
| client_encoding | UTF8 (source: client) |
| DateStyle | ISO, MDY (source: configuration file) |
| default_statistics_target | 100 (source: default) |
| default_text_search_config | pg_catalog.english (source: configuration file) |
| dynamic_shared_memory_type | posix (source: configuration file) |
| effective_cache_size | 524288 × 8kB (source: default) |
| huge_pages | try (source: default) |
| jit | on (source: default) |
| lc_messages | en_US.utf8 (source: configuration file) |
| lc_monetary | en_US.utf8 (source: configuration file) |
| lc_numeric | en_US.utf8 (source: configuration file) |
| lc_time | en_US.utf8 (source: configuration file) |
| listen_addresses | (set) (source: configuration file) |
| log_timezone | Etc/UTC (source: configuration file) |
| maintenance_work_mem | 65536 × kB (source: default) |
| max_connections | 100 (source: configuration file) |
| max_parallel_workers_per_gather | 2 (source: default) |
| max_wal_size | 1024 × MB (source: configuration file) |
| max_worker_processes | 8 (source: default) |
| min_wal_size | 80 × MB (source: configuration file) |
| random_page_cost | 4 (source: default) |
| shared_buffers | 131072 × 8kB (source: command line) |
| shared_memory_size | 1074 × MB (source: default) |
| ssl | on (source: command line) |
| ssl_cert_file | (set) (source: command line) |
| ssl_key_file | (set) (source: command line) |
| TimeZone | Etc/UTC (source: configuration file) |
| work_mem | 4096 × kB (source: default) |

## 3. The timed searches (spec §13.5, §13.6, T11-48)

200 rounds, interleaved in one fixed mixed order, no warm-up; each call timed whole at the client, signed in with a key. Run time 74.5 minutes. Wrong answers: 1,064.

The order of every round: F9, M2, N12, N14, F7, N2, N7, N6, N11, B6, N9, B5, F2, F5, B1, N1, N19, N3, N16, F8, N17, N15, B3, F3, F6, B2, F1, M1, B4, N10, N8, N4, N13, N5, N18, F4.
Before round 1, one signed-in call refused before the database (`GET /search/artifacts` with no `q`) took the engine process's first-request work: 400 in 213.9 ms; it is in no search's times.
The engine's own start-up work (its search warm-up and refill pass): the run began 10 s after the engine answered /health, once none of its statements had run for 11 s (an overlap with a statement shorter than the 1 s poll is not excluded).

| # | Search | Parameters (first call) | Cold first call ms | Median ms | 95th percentile ms | Slowest ms | Failed calls | Refused at the time limit | Pass |
|---|--------|-------------------------|-------------------:|----------:|-------------------:|-----------:|-------------:|--------------------------:|------|
| N1 | Newest first, a word of class 0.001% | `q=knights` | 168.7 | 301.1 | 548.0 | 839.0 | 0 | 0 | **FAIL** |
| N2 | Newest first, a word of class 0.1% | `q=acoustic` | 203.8 | 274.8 | 507.6 | 993.5 | 0 | 0 | **FAIL** |
| N3 | Newest first, a word of class 0.4% | `q=horror` | 134.1 | 219.8 | 403.5 | 540.6 | 0 | 0 | pass |
| N4 | Newest first, a word of class 1% | `q=rooms` | 160.5 | 187.7 | 348.8 | 481.0 | 0 | 0 | pass |
| N5 | Newest first, a word of class 2% | `q=audience` | 143.0 | 168.1 | 325.2 | 379.7 | 0 | 0 | pass |
| N6 | Newest first, a word of class 5% | `q=website` | 128.3 | 127.3 | 297.9 | 557.4 | 0 | 0 | pass |
| N7 | Newest first, a word of class 10% | `q=beside` | 140.9 | 70.2 | 194.4 | 246.2 | 0 | 0 | pass |
| N8 | Newest first, the 50% word sell | `q=sell` | 50.7 | 107.7 | 261.7 | 424.1 | 0 | 0 | pass |
| N9 | Newest first, the three-letter start with the most matches | `q=sel` | 189.3 | 53.7 | 149.3 | 268.0 | 0 | 0 | pass |
| N10 | A 10% word with limit=100 | `q=literature&limit=100` | 176.9 | 274.2 | 540.6 | 1123.1 | 0 | 0 | **FAIL** |
| N11 | Ten words: two of each class from 10% down to 0.4% | `q=urban contact typically enemy materials streets provincial comic counties ceiling` | 299.8 | 296.6 | 639.6 | 1128.6 | 0 | 0 | **FAIL** |
| N12 | Two common words often together: a 10% word and sell | `q=mountains sell` | 248.1 | 90.7 | 199.8 | 393.9 | 0 | 0 | pass |
| N13 | Two common words rarely together: a 10% word and a 1% word | `q=beside bachelor` | 245.1 | 524.3 | 2055.9 | 2150.0 | 14 | 14 | **FAIL** |
| N14 | The 100th page of a 10% word (cursor read before the run) | `q=literature&cursor=(page 100)` | 122.3 | 194.7 | 379.3 | 499.4 | 0 | 0 | pass |
| N15 | A word in no listing | `q=adverse` | 48.9 | 53.1 | 156.0 | 300.8 | 0 | 0 | pass |
| N16 | The ignored word the alone, searched as a start of a word | `q=the` | 108.5 | 131.6 | 305.4 | 794.9 | 0 | 0 | pass |
| N17 | A word held only by listings older than a year | `q=unwilling` | 1584.0 | 2048.5 | 2129.8 | 2479.5 | 134 | 134 | **FAIL** |
| N18 | A 10% word with a state and a category under which it has no match | `q=urban&category=services&state=CA` | 2104.2 | 1293.0 | 2104.2 | 3399.5 | 19 | 19 | **FAIL** |
| N19 | A common word (1% to 5% of listings) with a category, a state and a city under which it has 1 to 50 matches | `q=ridden&category=goods&state=CA&city=Town 2074` | 135.2 | 190.4 | 370.6 | 579.1 | 0 | 0 | pass |
| F1 | A 10% word, intent=sell | `q=contact&intent=sell` | 80.8 | 129.5 | 289.7 | 486.8 | 0 | 0 | pass |
| F2 | A 10% word, category=goods | `q=beside&category=goods` | 87.4 | 96.8 | 189.7 | 330.6 | 0 | 0 | pass |
| F3 | A 10% word, category=property | `q=literature&category=property` | 148.4 | 199.4 | 379.3 | 441.6 | 0 | 0 | pass |
| F4 | A 10% word, the largest state | `q=urban&state=CA` | 207.0 | 185.5 | 327.9 | 638.7 | 0 | 0 | pass |
| F5 | A 10% word, the smallest state | `q=contact&state=WY` | 353.8 | 568.0 | 1859.8 | 2163.7 | 8 | 8 | **FAIL** |
| F6 | A 10% word, a state and a city (a different city each round) | `q=beside&state=AL&city=Town 18` | 157.7 | 219.0 | 426.4 | 743.4 | 0 | 0 | pass |
| F7 | A 10% word, a ZIP (a different ZIP each round) | `q=literature&zip=10031` | 174.4 | 190.1 | 378.9 | 644.7 | 0 | 0 | pass |
| F8 | A 10% word, a value range of 10 to 500 USD | `q=urban&valueUnit=USD&valueMin=10&valueMax=500` | 157.7 | 247.4 | 475.0 | 1107.5 | 0 | 0 | pass |
| F9 | A 10% word, a time window of one month | `q=mountains&timeFrom=2026-05-01T00:00:00Z&timeTo=2026-05-31T23:59:59Z` | 2086.5 | 2091.7 | 2148.2 | 2316.0 | 200 | 200 | **FAIL** |
| M1 | A 10% word, category=goods, the largest state, the value range and the time window | `q=contact&category=goods&state=CA&valueUnit=USD&valueMin=10&valueMax=500&timeFrom=2026-05-01T00:00:00Z&timeTo=2026-05-31T23:59:59Z` | 2067.0 | 2062.5 | 2114.8 | 2204.7 | 200 | 200 | **FAIL** |
| M2 | A 10% word, category=services, a state of about 8%, the value range and the time window | `q=mountains&category=services&state=TX&valueUnit=USD&valueMin=10&valueMax=500&timeFrom=2026-05-01T00:00:00Z&timeTo=2026-05-31T23:59:59Z` | 2057.1 | 1615.6 | 2125.4 | 2179.7 | 65 | 65 | **FAIL** |
| B1 | Best match, a word of class 0.1% | `q=tribes&sort=best` | 243.1 | 387.3 | 596.7 | 847.8 | 0 | 0 | **FAIL** |
| B2 | Best match, a word of class 0.4% | `q=blade&sort=best` | 523.5 | 639.9 | 1040.7 | 2125.8 | 2 | 2 | **FAIL** |
| B3 | Best match, the 20th page of a 0.4% word (cursor read before the run) | `q=experimental&sort=best&cursor=(page 20)` | 662.1 | 719.9 | 1455.0 | 2214.3 | 2 | 2 | **FAIL** |
| B4 | Best match, a word of class 1% | `q=pleasure&sort=best` | 1643.9 | 1334.7 | 2101.6 | 2460.2 | 20 | 20 | not judged |
| B5 | Best match, a word of class 5% | `q=crowd&sort=best` | 2047.8 | 2068.4 | 2146.6 | 2812.8 | 200 | 200 | not judged |
| B6 | Best match, a word of class 10% | `q=mountains&sort=best` | 2098.0 | 2066.2 | 2150.8 | 2225.0 | 200 | 200 | not judged |

Judged searches passed: 19 of 33.

The first failed calls:

- F9, round 1: time limit (422)
- M2, round 1: time limit (422)
- B6, round 1: time limit (422)
- B5, round 1: time limit (422)
- M1, round 1: time limit (422)
- N18, round 1: time limit (422)
- F9, round 2: time limit (422)
- M2, round 2: time limit (422)
- B6, round 2: time limit (422)
- B5, round 2: time limit (422)
- M1, round 2: time limit (422)
- F9, round 3: time limit (422)
- B6, round 3: time limit (422)
- B5, round 3: time limit (422)
- N17, round 3: time limit (422)
- M1, round 3: time limit (422)
- F9, round 4: time limit (422)
- B6, round 4: time limit (422)
- B5, round 4: time limit (422)
- M1, round 4: time limit (422)

## 6. The time limit (spec §10.2, §13.6 rule 8)

The slowest single newest-first call, cold calls included: 3399.5 ms (N18). 2,000 ms is less than twice that call: the limit would be raised to 7,000 ms, above the ceiling of 5,000 ms, so the value goes to Ivan.

Pages timed with a cursor read before the run: N14 page 100, B3 page 20.

## 4. The plans of statement 2 (spec §13.8 item 4)

**N1** `q=knights`: 7 statement(s) sent; statement 2 ran in 27.5 ms under EXPLAIN.

```
Limit  (cost=50606.45..50606.58 rows=51 width=24) (actual time=27.456..27.466 rows=51 loops=1)
  Buffers: shared hit=6086
  ->  Sort  (cost=50606.45..50608.69 rows=893 width=24) (actual time=27.455..27.461 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 30kB
        Buffers: shared hit=6086
        ->  Append  (cost=50554.23..50576.66 rows=893 width=24) (actual time=27.338..27.443 rows=79 loops=1)
              Buffers: shared hit=6086
              CTE Recent
                ->  Limit  (cost=0.43..44832.19 rows=4 width=24) (actual time=27.277..27.279 rows=0 loops=1)
                      Buffers: shared hit=6003
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=4 width=24) (actual time=27.277..27.278 rows=0 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''knight'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 50000
                            Buffers: shared hit=6003
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.022..19.209 rows=50000 loops=1)
                                  Buffers: shared hit=6003
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.022..15.943 rows=50000 loops=1)
                                        Buffers: shared hit=6003
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=2235.17..5721.94 rows=889 width=24) (actual time=0.043..0.119 rows=79 loops=1)
                      Recheck Cond: (("SearchWords" @@ '''knight'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      Heap Blocks: exact=79
                      Buffers: shared hit=83
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2234.95 rows=889 width=0) (actual time=0.035..0.035 rows=79 loops=1)
                            Index Cond: ("SearchWords" @@ '''knight'':*'::tsquery)
                            Buffers: shared hit=4
              ->  Result  (cost=0.10..0.18 rows=4 width=24) (actual time=27.287..27.288 rows=0 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=6003
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=0.09..0.10 rows=1 width=8) (actual time=27.282..27.283 rows=1 loops=1)
                            Buffers: shared hit=6003
                            ->  CTE Scan on "Recent"  (cost=0.00..0.08 rows=4 width=0) (actual time=27.279..27.279 rows=0 loops=1)
                                  Buffers: shared hit=6003
                    ->  CTE Scan on "Recent" r  (cost=0.10..0.18 rows=4 width=24) (never executed)
              ->  Result  (cost=0.10..17.88 rows=889 width=24) (actual time=0.049..0.145 rows=79 loops=1)
                    One-Time Filter: ($3 < 51)
                    Buffers: shared hit=83
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=0.09..0.10 rows=1 width=8) (actual time=0.002..0.003 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.08 rows=4 width=0) (actual time=0.001..0.001 rows=0 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.10..17.88 rows=889 width=24) (actual time=0.044..0.133 rows=79 loops=1)
                          Buffers: shared hit=83
Planning:
  Buffers: shared hit=2
Planning Time: 1.023 ms
Execution Time: 27.520 ms
```

**N2** `q=acoustic`: 7 statement(s) sent; statement 2 ran in 31.8 ms under EXPLAIN.

```
Limit  (cost=79632.61..79632.73 rows=51 width=24) (actual time=31.706..31.721 rows=51 loops=1)
  Buffers: shared hit=4689
  ->  Sort  (cost=79632.61..79654.33 rows=8689 width=24) (actual time=31.704..31.713 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=4689
        ->  Append  (cost=79124.52..79342.72 rows=8689 width=24) (actual time=31.654..31.693 rows=51 loops=1)
              Buffers: shared hit=4689
              CTE Recent
                ->  Limit  (cost=0.43..44832.19 rows=43 width=24) (actual time=0.707..31.557 rows=51 loops=1)
                      Buffers: shared hit=4689
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=43 width=24) (actual time=0.706..31.543 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''acoust'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 39113
                            Buffers: shared hit=4689
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.027..22.746 rows=39164 loops=1)
                                  Buffers: shared hit=4689
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.026..18.745 rows=39164 loops=1)
                                        Buffers: shared hit=4689
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=2277.04..34291.35 rows=8646 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''acoust'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2274.87 rows=8646 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''acoust'':*'::tsquery)
              ->  Result  (cost=0.98..1.84 rows=43 width=24) (actual time=31.653..31.667 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=4689
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=0.97..0.98 rows=1 width=8) (actual time=31.646..31.647 rows=1 loops=1)
                            Buffers: shared hit=4689
                            ->  CTE Scan on "Recent"  (cost=0.00..0.86 rows=43 width=0) (actual time=0.710..31.617 rows=51 loops=1)
                                  Buffers: shared hit=4689
                    ->  CTE Scan on "Recent" r  (cost=0.98..1.84 rows=43 width=24) (actual time=0.001..0.007 rows=51 loops=1)
              ->  Result  (cost=0.98..173.90 rows=8646 width=24) (actual time=0.015..0.016 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=0.97..0.98 rows=1 width=8) (actual time=0.013..0.013 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.86 rows=43 width=0) (actual time=0.001..0.005 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.98..173.90 rows=8646 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 1.609 ms
Execution Time: 31.790 ms
```

**N3** `q=horror`: 7 statement(s) sent; statement 2 ran in 9.1 ms under EXPLAIN.

```
Limit  (cost=128767.95..128768.08 rows=51 width=24) (actual time=9.056..9.069 rows=51 loops=1)
  Buffers: shared hit=1333
  ->  Sort  (cost=128767.95..128849.69 rows=32696 width=24) (actual time=9.053..9.061 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=1333
        ->  Append  (cost=126858.58..127677.14 rows=32696 width=24) (actual time=9.007..9.042 rows=51 loops=1)
              Buffers: shared hit=1333
              CTE Recent
                ->  Limit  (cost=0.43..14027.55 rows=51 width=24) (actual time=0.094..8.957 rows=51 loops=1)
                      Buffers: shared hit=1333
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=163 width=24) (actual time=0.094..8.949 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''horror'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 11150
                            Buffers: shared hit=1333
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.025..6.141 rows=11201 loops=1)
                                  Buffers: shared hit=1333
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.025..5.000 rows=11201 loops=1)
                                        Buffers: shared hit=1333
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=2409.90..112829.88 rows=32645 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''horror'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2401.74 rows=32645 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''horror'':*'::tsquery)
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=9.006..9.019 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=1333
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=9.000..9.001 rows=1 loops=1)
                            Buffers: shared hit=1333
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.096..8.985 rows=51 loops=1)
                                  Buffers: shared hit=1333
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.000..0.005 rows=51 loops=1)
              ->  Result  (cost=1.16..654.06 rows=32645 width=24) (actual time=0.013..0.013 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.011..0.011 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.000..0.005 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..654.06 rows=32645 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 1.739 ms
Execution Time: 9.143 ms
```

**N4** `q=rooms`: 7 statement(s) sent; statement 2 ran in 5.6 ms under EXPLAIN.

```
Limit  (cost=246987.60..246987.73 rows=51 width=24) (actual time=5.476..5.492 rows=51 loops=1)
  Buffers: shared hit=621
  ->  Sort  (cost=246987.60..247181.80 rows=77677 width=24) (actual time=5.474..5.483 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=621
        ->  Append  (cost=242453.05..244396.13 rows=77677 width=24) (actual time=5.417..5.459 rows=51 loops=1)
              Buffers: shared hit=621
              CTE Recent
                ->  Limit  (cost=0.43..5893.27 rows=51 width=24) (actual time=0.155..5.365 rows=51 loops=1)
                      Buffers: shared hit=621
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=388 width=24) (actual time=0.154..5.356 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''room'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 5214
                            Buffers: shared hit=621
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.030..3.674 rows=5265 loops=1)
                                  Buffers: shared hit=621
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.030..2.970 rows=5265 loops=1)
                                        Buffers: shared hit=621
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=2662.56..236558.62 rows=77626 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''room'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2643.15 rows=77626 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''room'':*'::tsquery)
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=5.415..5.431 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=621
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=5.409..5.410 rows=1 loops=1)
                            Buffers: shared hit=621
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.158..5.393 rows=51 loops=1)
                                  Buffers: shared hit=621
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.001..0.007 rows=51 loops=1)
              ->  Result  (cost=1.16..1553.68 rows=77626 width=24) (actual time=0.016..0.017 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.014..0.014 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.001..0.006 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..1553.68 rows=77626 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 2.380 ms
Execution Time: 5.584 ms
```

**N5** `q=audience`: 7 statement(s) sent; statement 2 ran in 3.1 ms under EXPLAIN.

```
Limit  (cost=432233.96..432234.09 rows=51 width=24) (actual time=3.028..3.042 rows=51 loops=1)
  Buffers: shared hit=390
  ->  Sort  (cost=432233.96..432643.63 rows=163869 width=24) (actual time=3.026..3.035 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=390
        ->  Append  (cost=422669.06..426766.94 rows=163869 width=24) (actual time=2.977..3.015 rows=51 loops=1)
              Buffers: shared hit=390
              CTE Recent
                ->  Limit  (cost=0.43..2792.15 rows=51 width=24) (actual time=0.125..2.830 rows=51 loops=1)
                      Buffers: shared hit=390
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=819 width=24) (actual time=0.125..2.823 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''audienc'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 3189
                            Buffers: shared hit=390
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.027..2.012 rows=3240 loops=1)
                                  Buffers: shared hit=390
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.027..1.664 rows=3240 loops=1)
                                        Buffers: shared hit=390
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=3143.28..419875.74 rows=163818 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''audienc'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..3102.32 rows=163818 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''audienc'':*'::tsquery)
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=2.975..2.989 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=390
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=2.969..2.970 rows=1 loops=1)
                            Buffers: shared hit=390
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.128..2.958 rows=51 loops=1)
                                  Buffers: shared hit=390
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.001..0.006 rows=51 loops=1)
              ->  Result  (cost=1.16..3277.52 rows=163818 width=24) (actual time=0.014..0.015 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.012..0.013 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.000..0.005 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..3277.52 rows=163818 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 1.747 ms
Execution Time: 3.112 ms
```

**N6** `q=website`: 7 statement(s) sent; statement 2 ran in 1.5 ms under EXPLAIN.

```
Limit  (cost=746980.21..746980.34 rows=51 width=24) (actual time=1.390..1.407 rows=51 loops=1)
  Buffers: shared hit=134
  ->  Sort  (cost=746980.21..747987.43 rows=402889 width=24) (actual time=1.388..1.398 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=134
        ->  Append  (cost=723465.59..733538.98 rows=402889 width=24) (actual time=1.328..1.373 rows=51 loops=1)
              Buffers: shared hit=134
              CTE Recent
                ->  Limit  (cost=0.43..1135.70 rows=51 width=24) (actual time=0.082..1.282 rows=51 loops=1)
                      Buffers: shared hit=134
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=2014 width=24) (actual time=0.082..1.274 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''websit'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 1036
                            Buffers: shared hit=134
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.034..0.913 rows=1087 loops=1)
                                  Buffers: shared hit=134
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.034..0.762 rows=1087 loops=1)
                                        Buffers: shared hit=134
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=4471.83..722328.73 rows=402838 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''websit'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..4371.13 rows=402839 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''websit'':*'::tsquery)
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=1.327..1.344 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=134
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=1.321..1.322 rows=1 loops=1)
                            Buffers: shared hit=134
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.086..1.308 rows=51 loops=1)
                                  Buffers: shared hit=134
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.001..0.007 rows=51 loops=1)
              ->  Result  (cost=1.16..8057.92 rows=402838 width=24) (actual time=0.017..0.017 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.015..0.015 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.000..0.006 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..8057.92 rows=402838 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 2.448 ms
Execution Time: 1.492 ms
```

**N7** `q=beside`: 7 statement(s) sent; statement 2 ran in 3.8 ms under EXPLAIN.

```
Limit  (cost=1045183.38..1045183.51 rows=51 width=24) (actual time=3.406..3.462 rows=51 loops=1)
  Buffers: shared hit=69
  ->  Sort  (cost=1045183.38..1047168.01 rows=793849 width=24) (actual time=3.399..3.430 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=69
        ->  Append  (cost=998851.51..1018698.89 rows=793849 width=24) (actual time=3.017..3.189 rows=51 loops=1)
              Buffers: shared hit=69
              CTE Recent
                ->  Limit  (cost=0.43..576.50 rows=51 width=24) (actual time=0.135..2.827 rows=51 loops=1)
                      Buffers: shared hit=69
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=3969 width=24) (actual time=0.133..2.795 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''besid'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 456
                            Buffers: shared hit=69
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.107..1.941 rows=507 loops=1)
                                  Buffers: shared hit=69
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.105..1.548 rows=507 loops=1)
                                        Buffers: shared hit=69
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=6648.50..998273.85 rows=793798 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''besid'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..6450.05 rows=793799 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''besid'':*'::tsquery)
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=3.014..3.084 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=69
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=2.994..2.998 rows=1 loops=1)
                            Buffers: shared hit=69
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.145..2.938 rows=51 loops=1)
                                  Buffers: shared hit=69
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.003..0.031 rows=51 loops=1)
              ->  Result  (cost=1.16..15877.12 rows=793798 width=24) (actual time=0.064..0.067 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.056..0.058 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.001..0.023 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..15877.12 rows=793798 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 11.729 ms
Execution Time: 3.829 ms
```

**N8** `q=sell`: 7 statement(s) sent; statement 2 ran in 0.6 ms under EXPLAIN.

```
Limit  (cost=1291205.12..1291205.25 rows=51 width=24) (actual time=0.389..0.536 rows=51 loops=1)
  Buffers: shared hit=25
  ->  Sort  (cost=1291205.12..1301339.75 rows=4053852 width=24) (actual time=0.387..0.411 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=25
        ->  Append  (cost=1054612.54..1155960.00 rows=4053852 width=24) (actual time=0.318..0.376 rows=51 loops=1)
              Buffers: shared hit=25
              CTE Recent
                ->  Limit  (cost=0.43..113.23 rows=51 width=24) (actual time=0.051..0.275 rows=51 loops=1)
                      Buffers: shared hit=25
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=20271 width=24) (actual time=0.050..0.265 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''sell'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 56
                            Buffers: shared hit=25
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.040..0.198 rows=107 loops=1)
                                  Buffers: shared hit=25
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.040..0.179 rows=107 loops=1)
                                        Buffers: shared hit=25
              CTE Matched
                ->  Seq Scan on "Artifacts" a_1  (cost=0.00..1054498.15 rows=4053801 width=24) (never executed)
                      Filter: (("DeletedAt" IS NULL) AND (("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''sell'':*'::tsquery) AND ("Status" = 0))
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=0.317..0.339 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=25
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.311..0.313 rows=1 loops=1)
                            Buffers: shared hit=25
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.055..0.300 rows=51 loops=1)
                                  Buffers: shared hit=25
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.001..0.009 rows=51 loops=1)
              ->  Result  (cost=1.16..81077.18 rows=4053801 width=24) (actual time=0.016..0.019 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.015..0.017 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.000..0.008 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..81077.18 rows=4053801 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 3.944 ms
Execution Time: 0.645 ms
```

**N9** `q=sel`: 7 statement(s) sent; statement 2 ran in 1.0 ms under EXPLAIN.

```
Limit  (cost=1293662.64..1293662.76 rows=51 width=24) (actual time=0.766..0.795 rows=51 loops=1)
  Buffers: shared hit=25
  ->  Sort  (cost=1293662.64..1303902.59 rows=4095980 width=24) (actual time=0.761..0.777 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=25
        ->  Append  (cost=1054611.37..1157012.03 rows=4095980 width=24) (actual time=0.455..0.730 rows=51 loops=1)
              Buffers: shared hit=25
              CTE Recent
                ->  Limit  (cost=0.43..112.06 rows=51 width=24) (actual time=0.083..0.374 rows=51 loops=1)
                      Buffers: shared hit=25
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=20482 width=24) (actual time=0.082..0.360 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''sel'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 56
                            Buffers: shared hit=25
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.068..0.262 rows=107 loops=1)
                                  Buffers: shared hit=25
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.066..0.233 rows=107 loops=1)
                                        Buffers: shared hit=25
              CTE Matched
                ->  Seq Scan on "Artifacts" a_1  (cost=0.00..1054498.15 rows=4095929 width=24) (never executed)
                      Filter: (("DeletedAt" IS NULL) AND (("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''sel'':*'::tsquery) AND ("Status" = 0))
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=0.453..0.483 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=25
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.442..0.443 rows=1 loops=1)
                            Buffers: shared hit=25
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.089..0.418 rows=51 loops=1)
                                  Buffers: shared hit=25
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.002..0.014 rows=51 loops=1)
              ->  Result  (cost=1.16..81919.74 rows=4095929 width=24) (actual time=0.225..0.227 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.218..0.219 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.001..0.018 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..81919.74 rows=4095929 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 4.979 ms
Execution Time: 1.041 ms
```

**N10** `q=literature&limit=100`: 7 statement(s) sent; statement 2 ran in 1.5 ms under EXPLAIN.

```
Limit  (cost=1050173.31..1050173.56 rows=101 width=24) (actual time=1.382..1.410 rows=101 loops=1)
  Buffers: shared hit=116
  ->  Sort  (cost=1050173.31..1052161.63 rows=795326 width=24) (actual time=1.381..1.394 rows=101 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 32kB
        Buffers: shared hit=116
        ->  Append  (cost=999834.00..1019719.44 rows=795326 width=24) (actual time=1.278..1.356 rows=101 loops=1)
              Buffers: shared hit=116
              CTE Recent
                ->  Limit  (cost=0.43..1138.98 rows=101 width=24) (actual time=0.049..1.208 rows=101 loops=1)
                      Buffers: shared hit=116
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=3977 width=24) (actual time=0.049..1.193 rows=101 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''literatur'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 825
                            Buffers: shared hit=116
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.036..0.752 rows=926 loops=1)
                                  Buffers: shared hit=116
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.035..0.624 rows=926 loops=1)
                                        Buffers: shared hit=116
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=6654.69..998692.74 rows=795225 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''literatur'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..6455.88 rows=795227 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''literatur'':*'::tsquery)
              ->  Result  (cost=2.28..4.30 rows=101 width=24) (actual time=1.277..1.310 rows=101 loops=1)
                    One-Time Filter: ($2 = 101)
                    Buffers: shared hit=116
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=2.27..2.28 rows=1 width=8) (actual time=1.271..1.271 rows=1 loops=1)
                            Buffers: shared hit=116
                            ->  CTE Scan on "Recent"  (cost=0.00..2.02 rows=101 width=0) (actual time=0.052..1.253 rows=101 loops=1)
                                  Buffers: shared hit=116
                    ->  CTE Scan on "Recent" r  (cost=2.28..4.30 rows=101 width=24) (actual time=0.001..0.014 rows=101 loops=1)
              ->  Result  (cost=2.28..15906.78 rows=795225 width=24) (actual time=0.027..0.028 rows=0 loops=1)
                    One-Time Filter: ($3 < 101)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=2.27..2.28 rows=1 width=8) (actual time=0.025..0.026 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..2.02 rows=101 width=0) (actual time=0.000..0.012 rows=101 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=2.28..15906.78 rows=795225 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 2.316 ms
Execution Time: 1.494 ms
```

**N11** `q=urban contact typically enemy materials streets provincial comic counties ceiling`: 2 statement(s) sent; statement 2 ran in 188.4 ms under EXPLAIN.

```
Limit  (cost=48495.06..48495.07 rows=2 width=24) (actual time=188.266..188.278 rows=0 loops=1)
  Buffers: shared hit=7200
  ->  Sort  (cost=48495.06..48495.07 rows=2 width=24) (actual time=188.264..188.275 rows=0 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 25kB
        Buffers: shared hit=7200
        ->  Append  (cost=48494.97..48495.05 rows=2 width=24) (actual time=188.254..188.265 rows=0 loops=1)
              Buffers: shared hit=7200
              CTE Recent
                ->  Limit  (cost=0.43..45957.19 rows=1 width=24) (actual time=53.220..53.224 rows=0 loops=1)
                      Buffers: shared hit=6003
                      ->  Subquery Scan on a  (cost=0.43..45957.19 rows=1 width=24) (actual time=53.219..53.222 rows=0 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''urban'''::tsquery) AND (a."SearchWords" @@ '''contact'''::tsquery) AND (a."SearchWords" @@ '''typic'''::tsquery) AND (a."SearchWords" @@ '''enemi'''::tsquery) AND (a."SearchWords" @@ '''materi'''::tsquery) AND (a."SearchWords" @@ '''street'''::tsquery) AND (a."SearchWords" @@ '''provinci'''::tsquery) AND (a."SearchWords" @@ '''comic'''::tsquery) AND (a."SearchWords" @@ '''counti'''::tsquery) AND (a."SearchWords" @@ '''ceil'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 50000
                            Buffers: shared hit=6003
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.031..37.508 rows=50000 loops=1)
                                  Buffers: shared hit=6003
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.031..30.576 rows=50000 loops=1)
                                        Buffers: shared hit=6003
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=2533.70..2537.74 rows=1 width=24) (actual time=135.006..135.007 rows=0 loops=1)
                      Recheck Cond: (("SearchWords" @@ '''urban'''::tsquery) AND ("SearchWords" @@ '''contact'''::tsquery) AND ("SearchWords" @@ '''typic'''::tsquery) AND ("SearchWords" @@ '''enemi'''::tsquery) AND ("SearchWords" @@ '''materi'''::tsquery) AND ("SearchWords" @@ '''street'''::tsquery) AND ("SearchWords" @@ '''provinci'''::tsquery) AND ("SearchWords" @@ '''comic'''::tsquery) AND ("SearchWords" @@ '''counti'''::tsquery) AND ("SearchWords" @@ '''ceil'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      Buffers: shared hit=1197
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2533.70 rows=1 width=0) (actual time=135.001..135.001 rows=0 loops=1)
                            Index Cond: (("SearchWords" @@ '''urban'''::tsquery) AND ("SearchWords" @@ '''contact'''::tsquery) AND ("SearchWords" @@ '''typic'''::tsquery) AND ("SearchWords" @@ '''enemi'''::tsquery) AND ("SearchWords" @@ '''materi'''::tsquery) AND ("SearchWords" @@ '''street'''::tsquery) AND ("SearchWords" @@ '''provinci'''::tsquery) AND ("SearchWords" @@ '''comic'''::tsquery) AND ("SearchWords" @@ '''counti'''::tsquery) AND ("SearchWords" @@ '''ceil'':*'::tsquery))
                            Buffers: shared hit=1197
              ->  Result  (cost=0.04..0.06 rows=1 width=24) (actual time=53.234..53.238 rows=0 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=6003
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=0.02..0.03 rows=1 width=8) (actual time=53.229..53.230 rows=1 loops=1)
                            Buffers: shared hit=6003
                            ->  CTE Scan on "Recent"  (cost=0.00..0.02 rows=1 width=0) (actual time=53.223..53.224 rows=0 loops=1)
                                  Buffers: shared hit=6003
                    ->  CTE Scan on "Recent" r  (cost=0.04..0.06 rows=1 width=24) (never executed)
              ->  Result  (cost=0.04..0.06 rows=1 width=24) (actual time=135.015..135.017 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    Buffers: shared hit=1197
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=0.02..0.03 rows=1 width=8) (actual time=0.003..0.004 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.02 rows=1 width=0) (actual time=0.001..0.001 rows=0 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.04..0.06 rows=1 width=24) (actual time=135.008..135.008 rows=0 loops=1)
                          Buffers: shared hit=1197
Planning:
  Buffers: shared hit=2
Planning Time: 14.700 ms
Execution Time: 188.381 ms
```

**N12** `q=mountains sell`: 7 statement(s) sent; statement 2 ran in 1.2 ms under EXPLAIN.

```
Limit  (cost=745928.91..745929.04 rows=51 width=24) (actual time=1.073..1.088 rows=51 loops=1)
  Buffers: shared hit=120
  ->  Sort  (cost=745928.91..746930.46 rows=400621 width=24) (actual time=1.071..1.080 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=120
        ->  Append  (cost=722546.66..732563.34 rows=400621 width=24) (actual time=0.995..1.035 rows=51 loops=1)
              Buffers: shared hit=120
              CTE Recent
                ->  Limit  (cost=0.43..1145.11 rows=51 width=24) (actual time=0.087..0.960 rows=51 loops=1)
                      Buffers: shared hit=120
                      ->  Subquery Scan on a  (cost=0.43..44957.19 rows=2003 width=24) (actual time=0.086..0.953 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''mountain'''::tsquery) AND (a."SearchWords" @@ '''sell'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 919
                            Buffers: shared hit=120
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.032..0.666 rows=970 loops=1)
                                  Buffers: shared hit=120
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.032..0.549 rows=970 loops=1)
                                        Buffers: shared hit=120
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=4470.83..721400.38 rows=400570 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''mountain'''::tsquery) AND ("SearchWords" @@ '''sell'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..4370.69 rows=400570 width=0) (never executed)
                            Index Cond: (("SearchWords" @@ '''mountain'''::tsquery) AND ("SearchWords" @@ '''sell'':*'::tsquery))
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=0.994..1.010 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=120
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.990..0.990 rows=1 loops=1)
                            Buffers: shared hit=120
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.090..0.980 rows=51 loops=1)
                                  Buffers: shared hit=120
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.000..0.007 rows=51 loops=1)
              ->  Result  (cost=1.16..8012.56 rows=400570 width=24) (actual time=0.014..0.014 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.012..0.013 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.000..0.006 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..8012.56 rows=400570 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 3.447 ms
Execution Time: 1.170 ms
```

**N13** `q=beside bachelor`: 7 statement(s) sent; statement 2 ran in 75.5 ms under EXPLAIN.

```
Limit  (cost=76797.15..76797.28 rows=51 width=24) (actual time=75.290..75.314 rows=51 loops=1)
  Buffers: shared hit=5776
  ->  Sort  (cost=76797.15..76816.79 rows=7853 width=24) (actual time=75.286..75.300 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=5776
        ->  Append  (cost=76337.95..76535.16 rows=7853 width=24) (actual time=75.199..75.262 rows=51 loops=1)
              Buffers: shared hit=5776
              CTE Recent
                ->  Limit  (cost=0.43..44957.19 rows=39 width=24) (actual time=0.318..74.909 rows=51 loops=1)
                      Buffers: shared hit=5776
                      ->  Subquery Scan on a  (cost=0.43..44957.19 rows=39 width=24) (actual time=0.318..74.887 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''besid'''::tsquery) AND (a."SearchWords" @@ '''bachelor'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 48094
                            Buffers: shared hit=5776
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.055..52.924 rows=48145 loops=1)
                                  Buffers: shared hit=5776
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.054..43.842 rows=48145 loops=1)
                                        Buffers: shared hit=5776
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=2298.76..31379.86 rows=7814 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''besid'''::tsquery) AND ("SearchWords" @@ '''bachelor'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2296.80 rows=7814 width=0) (never executed)
                            Index Cond: (("SearchWords" @@ '''besid'''::tsquery) AND ("SearchWords" @@ '''bachelor'':*'::tsquery))
              ->  Result  (cost=0.89..1.67 rows=39 width=24) (actual time=75.197..75.221 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=5776
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=0.88..0.89 rows=1 width=8) (actual time=75.187..75.189 rows=1 loops=1)
                            Buffers: shared hit=5776
                            ->  CTE Scan on "Recent"  (cost=0.00..0.78 rows=39 width=0) (actual time=0.324..75.100 rows=51 loops=1)
                                  Buffers: shared hit=5776
                    ->  CTE Scan on "Recent" r  (cost=0.89..1.67 rows=39 width=24) (actual time=0.001..0.010 rows=51 loops=1)
              ->  Result  (cost=0.89..157.17 rows=7814 width=24) (actual time=0.023..0.024 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=0.88..0.89 rows=1 width=8) (actual time=0.020..0.020 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.78 rows=39 width=0) (actual time=0.001..0.009 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.89..157.17 rows=7814 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 5.635 ms
Execution Time: 75.480 ms
```

**N14** `q=literature&cursor=(page 100)`: 7 statement(s) sent; statement 2 ran in 1.1 ms under EXPLAIN.

```
Limit  (cost=1073360.53..1073360.65 rows=51 width=24) (actual time=0.901..0.924 rows=51 loops=1)
  Buffers: shared hit=56
  ->  Sort  (cost=1073360.53..1075336.23 rows=790283 width=24) (actual time=0.899..0.911 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=56
        ->  Append  (cost=1027236.77..1046995.01 rows=790283 width=24) (actual time=0.815..0.875 rows=51 loops=1)
              Buffers: shared hit=56
              CTE Recent
                ->  Limit  (cost=0.43..577.22 rows=51 width=24) (actual time=0.065..0.758 rows=51 loops=1)
                      Buffers: shared hit=56
                      ->  Subquery Scan on a  (cost=0.43..44978.27 rows=3977 width=24) (actual time=0.065..0.747 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''literatur'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 338
                            Buffers: shared hit=56
                            ->  Limit  (cost=0.43..44103.27 rows=50000 width=1222) (actual time=0.044..0.552 rows=389 loops=1)
                                  Buffers: shared hit=56
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7082688.35 rows=8029741 width=1222) (actual time=0.044..0.476 rows=389 loops=1)
                                        Index Cond: (ROW("CreatedAt", "Id") < ROW('2026-10-27 11:22:24.1392+00'::timestamp with time zone, '024af4e0-fe3d-4e31-b5db-d727eaf2aac9'::uuid))
                                        Buffers: shared hit=56
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=6653.44..1026658.39 rows=790232 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''literatur'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND (ROW("CreatedAt", "Id") < ROW('2026-10-27 11:22:24.1392+00'::timestamp with time zone, '024af4e0-fe3d-4e31-b5db-d727eaf2aac9'::uuid)))
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..6455.88 rows=795227 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''literatur'':*'::tsquery)
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=0.813..0.837 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=56
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.806..0.807 rows=1 loops=1)
                            Buffers: shared hit=56
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.070..0.791 rows=51 loops=1)
                                  Buffers: shared hit=56
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.001..0.010 rows=51 loops=1)
              ->  Result  (cost=1.16..15805.80 rows=790232 width=24) (actual time=0.021..0.022 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.019..0.019 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.000..0.009 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..15805.80 rows=790232 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 3.355 ms
Execution Time: 1.054 ms
```

**N15** `q=adverse`: 2 statement(s) sent; statement 2 ran in 90.5 ms under EXPLAIN.

```
Limit  (cost=50606.45..50606.58 rows=51 width=24) (actual time=90.348..90.357 rows=0 loops=1)
  Buffers: shared hit=6007
  ->  Sort  (cost=50606.45..50608.69 rows=893 width=24) (actual time=90.345..90.353 rows=0 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 25kB
        Buffers: shared hit=6007
        ->  Append  (cost=50554.23..50576.66 rows=893 width=24) (actual time=90.330..90.338 rows=0 loops=1)
              Buffers: shared hit=6007
              CTE Recent
                ->  Limit  (cost=0.43..44832.19 rows=4 width=24) (actual time=90.262..90.264 rows=0 loops=1)
                      Buffers: shared hit=6003
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=4 width=24) (actual time=90.260..90.262 rows=0 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''advers'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 50000
                            Buffers: shared hit=6003
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.052..65.584 rows=50000 loops=1)
                                  Buffers: shared hit=6003
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.051..54.461 rows=50000 loops=1)
                                        Buffers: shared hit=6003
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=2235.17..5721.94 rows=889 width=24) (actual time=0.035..0.036 rows=0 loops=1)
                      Recheck Cond: (("SearchWords" @@ '''advers'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      Buffers: shared hit=4
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2234.95 rows=889 width=0) (actual time=0.028..0.029 rows=0 loops=1)
                            Index Cond: ("SearchWords" @@ '''advers'':*'::tsquery)
                            Buffers: shared hit=4
              ->  Result  (cost=0.10..0.18 rows=4 width=24) (actual time=90.282..90.284 rows=0 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=6003
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=0.09..0.10 rows=1 width=8) (actual time=90.274..90.275 rows=1 loops=1)
                            Buffers: shared hit=6003
                            ->  CTE Scan on "Recent"  (cost=0.00..0.08 rows=4 width=0) (actual time=90.265..90.266 rows=0 loops=1)
                                  Buffers: shared hit=6003
                    ->  CTE Scan on "Recent" r  (cost=0.10..0.18 rows=4 width=24) (never executed)
              ->  Result  (cost=0.10..17.88 rows=889 width=24) (actual time=0.045..0.046 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    Buffers: shared hit=4
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=0.09..0.10 rows=1 width=8) (actual time=0.005..0.006 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.08 rows=4 width=0) (actual time=0.002..0.002 rows=0 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.10..17.88 rows=889 width=24) (actual time=0.036..0.036 rows=0 loops=1)
                          Buffers: shared hit=4
Planning:
  Buffers: shared hit=2
Planning Time: 4.096 ms
Execution Time: 90.496 ms
```

**N16** `q=the`: 7 statement(s) sent; statement 2 ran in 3.2 ms under EXPLAIN.

```
Limit  (cost=481032.91..481033.04 rows=51 width=24) (actual time=3.083..3.106 rows=51 loops=1)
  Buffers: shared hit=212
  ->  Sort  (cost=481032.91..481511.20 rows=191314 width=24) (actual time=3.080..3.092 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=212
        ->  Append  (cost=469866.26..474650.27 rows=191314 width=24) (actual time=2.894..3.056 rows=51 loops=1)
              Buffers: shared hit=212
              CTE Recent
                ->  Limit  (cost=0.43..2392.08 rows=51 width=24) (actual time=0.087..2.811 rows=51 loops=1)
                      Buffers: shared hit=212
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=956 width=24) (actual time=0.086..2.798 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''the'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 1669
                            Buffers: shared hit=212
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.048..1.984 rows=1720 loops=1)
                                  Buffers: shared hit=212
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.048..1.649 rows=1720 loops=1)
                                        Buffers: shared hit=212
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=3295.20..467473.02 rows=191263 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''the'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..3247.38 rows=191263 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''the'':*'::tsquery)
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=2.893..2.917 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=212
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=2.884..2.885 rows=1 loops=1)
                            Buffers: shared hit=212
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.091..2.857 rows=51 loops=1)
                                  Buffers: shared hit=212
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.001..0.011 rows=51 loops=1)
              ->  Result  (cost=1.16..3826.42 rows=191263 width=24) (actual time=0.122..0.123 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.118..0.118 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.000..0.103 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..3826.42 rows=191263 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 4.000 ms
Execution Time: 3.244 ms
```

**N17** `q=unwilling`: 7 statement(s) sent; statement 2 ran in 436.8 ms under EXPLAIN.

```
Limit  (cost=252757.61..252757.74 rows=51 width=24) (actual time=432.852..432.880 rows=51 loops=1)
  Buffers: shared hit=80049 read=1
  ->  Sort  (cost=252757.61..252957.66 rows=80021 width=24) (actual time=432.849..432.867 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: top-N heapsort  Memory: 32kB
        Buffers: shared hit=80049 read=1
        ->  Append  (cost=248086.26..250087.94 rows=80021 width=24) (actual time=160.769..397.316 rows=80264 loops=1)
              Buffers: shared hit=80049 read=1
              CTE Recent
                ->  Limit  (cost=0.43..5716.48 rows=51 width=24) (actual time=52.660..52.664 rows=0 loops=1)
                      Buffers: shared hit=6003
                      ->  Subquery Scan on a  (cost=0.43..44832.19 rows=400 width=24) (actual time=52.659..52.663 rows=0 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''unwil'':*'::tsquery) AND (a."Status" = 0))
                            Rows Removed by Filter: 50000
                            Buffers: shared hit=6003
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1222) (actual time=0.032..36.941 rows=50000 loops=1)
                                  Buffers: shared hit=6003
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1222) (actual time=0.031..30.602 rows=50000 loops=1)
                                        Buffers: shared hit=6003
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=2672.71..242368.61 rows=79970 width=24) (actual time=108.077..276.446 rows=80264 loops=1)
                      Recheck Cond: (("SearchWords" @@ '''unwil'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
                      Rows Removed by Filter: 1
                      Heap Blocks: exact=74019
                      Buffers: shared hit=74046 read=1
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2652.72 rows=79970 width=0) (actual time=82.334..82.335 rows=80265 loops=1)
                            Index Cond: ("SearchWords" @@ '''unwil'':*'::tsquery)
                            Buffers: shared hit=28
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=52.675..52.678 rows=0 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=6003
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=52.670..52.671 rows=1 loops=1)
                            Buffers: shared hit=6003
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=52.663..52.664 rows=0 loops=1)
                                  Buffers: shared hit=6003
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (never executed)
              ->  Result  (cost=1.16..1600.56 rows=79970 width=24) (actual time=108.091..332.182 rows=80264 loops=1)
                    One-Time Filter: ($3 < 51)
                    Buffers: shared hit=74046 read=1
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.003..0.005 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.001..0.002 rows=0 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..1600.56 rows=79970 width=24) (actual time=108.082..315.248 rows=80264 loops=1)
                          Buffers: shared hit=74046 read=1
Planning:
  Buffers: shared hit=2
Planning Time: 2.369 ms
Execution Time: 436.835 ms
```

**N18** `q=urban&category=services&state=CA`: 2 statement(s) sent; statement 2 ran in 503.0 ms under EXPLAIN.

```
Limit  (cost=379321.65..379321.78 rows=51 width=24) (actual time=502.915..502.923 rows=0 loops=1)
  Buffers: shared hit=76902 read=43205
  ->  Sort  (cost=379321.65..379352.09 rows=12175 width=24) (actual time=502.913..502.921 rows=0 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 25kB
        Buffers: shared hit=76902 read=43205
        ->  Append  (cost=378609.93..378915.47 rows=12175 width=24) (actual time=502.904..502.912 rows=0 loops=1)
              Buffers: shared hit=76902 read=43205
              CTE Recent
                ->  Limit  (cost=0.43..37691.74 rows=51 width=24) (actual time=59.849..59.852 rows=0 loops=1)
                      Buffers: shared hit=6003
                      ->  Subquery Scan on a  (cost=0.43..45082.19 rows=61 width=24) (actual time=59.848..59.851 rows=0 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''urban'':*'::tsquery) AND (a."Status" = 0) AND ((a."Category")::text = 'services'::text) AND ((a."LocationState")::text = 'CA'::text))
                            Rows Removed by Filter: 50000
                            Buffers: shared hit=6003
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1138) (actual time=0.032..41.674 rows=50000 loops=1)
                                  Buffers: shared hit=6003
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1138) (actual time=0.031..33.871 rows=50000 loops=1)
                                        Buffers: shared hit=6003
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=4761.16..340917.03 rows=12124 width=24) (actual time=443.028..443.029 rows=0 loops=1)
                      Recheck Cond: ((("LocationState")::text = 'CA'::text) AND (("Category")::text = 'services'::text) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''urban'':*'::tsquery))
                      Rows Removed by Filter: 120531
                      Heap Blocks: exact=113239
                      Buffers: shared hit=70899 read=43205
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_State_Category"  (cost=0.00..4758.13 rows=122157 width=0) (actual time=45.191..45.192 rows=120531 loops=1)
                            Index Cond: ((("LocationState")::text = 'CA'::text) AND (("Category")::text = 'services'::text))
                            Buffers: shared read=865
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=59.863..59.865 rows=0 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=6003
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=59.858..59.859 rows=1 loops=1)
                            Buffers: shared hit=6003
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=59.852..59.852 rows=0 loops=1)
                                  Buffers: shared hit=6003
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (never executed)
              ->  Result  (cost=1.16..243.64 rows=12124 width=24) (actual time=443.037..443.038 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    Buffers: shared hit=70899 read=43205
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.003..0.004 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.001..0.002 rows=0 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..243.64 rows=12124 width=24) (actual time=443.030..443.030 rows=0 loops=1)
                          Buffers: shared hit=70899 read=43205
Planning:
  Buffers: shared hit=2
Planning Time: 3.151 ms
Execution Time: 503.009 ms
```

**N19** `q=ridden&category=goods&state=CA&city=Town 2074`: 7 statement(s) sent; statement 2 ran in 33.6 ms under EXPLAIN.

```
Limit  (cost=60940.22..60940.27 rows=21 width=24) (actual time=33.531..33.543 rows=30 loops=1)
  Buffers: shared hit=6370
  ->  Sort  (cost=60940.22..60940.27 rows=21 width=24) (actual time=33.530..33.538 rows=30 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 27kB
        Buffers: shared hit=6370
        ->  Append  (cost=60939.20..60939.76 rows=21 width=24) (actual time=33.058..33.523 rows=30 loops=1)
              Buffers: shared hit=6370
              CTE Recent
                ->  Limit  (cost=0.43..45332.19 rows=1 width=24) (actual time=32.852..32.854 rows=0 loops=1)
                      Buffers: shared hit=6003
                      ->  Subquery Scan on a  (cost=0.43..45332.19 rows=1 width=24) (actual time=32.852..32.853 rows=0 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''ridden'':*'::tsquery) AND (a."Status" = 0) AND ((a."Category")::text = 'goods'::text) AND ((a."LocationState")::text = 'CA'::text) AND (lower((a."LocationCity")::text) = 'town 2074'::text))
                            Rows Removed by Filter: 50000
                            Buffers: shared hit=6003
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=930) (actual time=0.021..22.443 rows=50000 loops=1)
                                  Buffers: shared hit=6003
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=930) (actual time=0.020..18.436 rows=50000 loops=1)
                                        Buffers: shared hit=6003
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=157.05..15606.97 rows=20 width=24) (actual time=0.187..0.632 rows=30 loops=1)
                      Recheck Cond: ((("LocationState")::text = 'CA'::text) AND (lower(("LocationCity")::text) = 'town 2074'::text) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''ridden'':*'::tsquery) AND (("Category")::text = 'goods'::text))
                      Rows Removed by Filter: 332
                      Heap Blocks: exact=361
                      Buffers: shared hit=367
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_City"  (cost=0.00..157.05 rows=4049 width=0) (actual time=0.073..0.074 rows=362 loops=1)
                            Index Cond: ((("LocationState")::text = 'CA'::text) AND (lower(("LocationCity")::text) = 'town 2074'::text))
                            Buffers: shared hit=6
              ->  Result  (cost=0.04..0.06 rows=1 width=24) (actual time=32.863..32.864 rows=0 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=6003
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=0.02..0.03 rows=1 width=8) (actual time=32.859..32.860 rows=1 loops=1)
                            Buffers: shared hit=6003
                            ->  CTE Scan on "Recent"  (cost=0.00..0.02 rows=1 width=0) (actual time=32.855..32.855 rows=0 loops=1)
                                  Buffers: shared hit=6003
                    ->  CTE Scan on "Recent" r  (cost=0.04..0.06 rows=1 width=24) (never executed)
              ->  Result  (cost=0.04..0.44 rows=20 width=24) (actual time=0.193..0.650 rows=30 loops=1)
                    One-Time Filter: ($3 < 51)
                    Buffers: shared hit=367
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=0.02..0.03 rows=1 width=8) (actual time=0.002..0.002 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.02 rows=1 width=0) (actual time=0.001..0.001 rows=0 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.04..0.44 rows=20 width=24) (actual time=0.188..0.641 rows=30 loops=1)
                          Buffers: shared hit=367
Planning:
  Buffers: shared hit=2
Planning Time: 1.334 ms
Execution Time: 33.596 ms
```

**F1** `q=contact&intent=sell`: 7 statement(s) sent; statement 2 ran in 1.1 ms under EXPLAIN.

```
Limit  (cost=180616.39..180616.52 rows=51 width=24) (actual time=1.025..1.036 rows=51 loops=1)
  Buffers: shared hit=147
  ->  Sort  (cost=180616.39..180626.40 rows=4004 width=24) (actual time=1.024..1.030 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=147
        ->  Append  (cost=180382.25..180482.81 rows=4004 width=24) (actual time=0.985..1.014 rows=51 loops=1)
              Buffers: shared hit=147
              CTE Recent
                ->  Limit  (cost=0.43..45207.19 rows=20 width=24) (actual time=0.048..0.958 rows=51 loops=1)
                      Buffers: shared hit=147
                      ->  Subquery Scan on a  (cost=0.43..45207.19 rows=20 width=24) (actual time=0.047..0.953 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''contact'':*'::tsquery) AND (a."Status" = 0) AND (lower(btrim((a."Intent")::text)) = 'sell'::text))
                            Rows Removed by Filter: 1106
                            Buffers: shared hit=147
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=711) (actual time=0.021..0.595 rows=1157 loops=1)
                                  Buffers: shared hit=147
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=711) (actual time=0.021..0.493 rows=1157 loops=1)
                                        Buffers: shared hit=147
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=1292.57..135174.59 rows=3984 width=24) (never executed)
                      Recheck Cond: ((lower(btrim(("Intent")::text)) = 'sell'::text) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''contact'':*'::tsquery))
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Intent"  (cost=0.00..1291.57 rows=40402 width=0) (never executed)
                            Index Cond: (lower(btrim(("Intent")::text)) = 'sell'::text)
              ->  Result  (cost=0.46..0.86 rows=20 width=24) (actual time=0.984..0.995 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=147
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=0.45..0.46 rows=1 width=8) (actual time=0.980..0.981 rows=1 loops=1)
                            Buffers: shared hit=147
                            ->  CTE Scan on "Recent"  (cost=0.00..0.40 rows=20 width=0) (actual time=0.050..0.973 rows=51 loops=1)
                                  Buffers: shared hit=147
                    ->  CTE Scan on "Recent" r  (cost=0.46..0.86 rows=20 width=24) (actual time=0.000..0.005 rows=51 loops=1)
              ->  Result  (cost=0.46..80.14 rows=3984 width=24) (actual time=0.010..0.011 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=0.45..0.46 rows=1 width=8) (actual time=0.009..0.009 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.40 rows=20 width=0) (actual time=0.000..0.004 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.46..80.14 rows=3984 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 1.453 ms
Execution Time: 1.091 ms
```

**F2** `q=beside&category=goods`: 7 statement(s) sent; statement 2 ran in 0.9 ms under EXPLAIN.

```
Limit  (cost=1036433.14..1036433.27 rows=51 width=24) (actual time=0.878..0.887 rows=51 loops=1)
  Buffers: shared hit=136
  ->  Sort  (cost=1036433.14..1037423.98 rows=396336 width=24) (actual time=0.876..0.882 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=136
        ->  Append  (cost=1013300.97..1023210.53 rows=396336 width=24) (actual time=0.838..0.866 rows=51 loops=1)
              Buffers: shared hit=136
              CTE Recent
                ->  Limit  (cost=0.43..1157.24 rows=51 width=24) (actual time=0.039..0.811 rows=51 loops=1)
                      Buffers: shared hit=136
                      ->  Subquery Scan on a  (cost=0.43..44957.19 rows=1982 width=24) (actual time=0.039..0.806 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''besid'':*'::tsquery) AND (a."Status" = 0) AND ((a."Category")::text = 'goods'::text))
                            Rows Removed by Filter: 1059
                            Buffers: shared hit=136
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1147) (actual time=0.021..0.573 rows=1110 loops=1)
                                  Buffers: shared hit=136
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1147) (actual time=0.021..0.480 rows=1110 loops=1)
                                        Buffers: shared hit=136
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=6549.12..1012142.57 rows=396285 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''besid'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND (("Category")::text = 'goods'::text))
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..6450.05 rows=793799 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''besid'':*'::tsquery)
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=0.837..0.848 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=136
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.834..0.834 rows=1 loops=1)
                            Buffers: shared hit=136
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.041..0.826 rows=51 loops=1)
                                  Buffers: shared hit=136
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.000..0.005 rows=51 loops=1)
              ->  Result  (cost=1.16..7926.86 rows=396285 width=24) (actual time=0.010..0.010 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.009..0.009 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.000..0.004 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..7926.86 rows=396285 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 1.510 ms
Execution Time: 0.942 ms
```

**F3** `q=literature&category=property`: 7 statement(s) sent; statement 2 ran in 9.9 ms under EXPLAIN.

```
Limit  (cost=1026291.10..1026291.23 rows=51 width=24) (actual time=9.784..9.800 rows=51 loops=1)
  Buffers: shared hit=1234
  ->  Sort  (cost=1026291.10..1026391.21 rows=40043 width=24) (actual time=9.783..9.792 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=1234
        ->  Append  (cost=1023952.95..1024955.18 rows=40043 width=24) (actual time=9.728..9.770 rows=51 loops=1)
              Buffers: shared hit=1234
              CTE Recent
                ->  Limit  (cost=0.43..11464.41 rows=51 width=24) (actual time=0.425..9.665 rows=51 loops=1)
                      Buffers: shared hit=1234
                      ->  Subquery Scan on a  (cost=0.43..44957.19 rows=200 width=24) (actual time=0.424..9.656 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''literatur'':*'::tsquery) AND (a."Status" = 0) AND ((a."Category")::text = 'property'::text))
                            Rows Removed by Filter: 10336
                            Buffers: shared hit=1234
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1147) (actual time=0.030..6.663 rows=10387 loops=1)
                                  Buffers: shared hit=1234
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1147) (actual time=0.030..5.488 rows=10387 loops=1)
                                        Buffers: shared hit=1234
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=6465.88..1012487.38 rows=39992 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''literatur'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND (("Category")::text = 'property'::text))
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..6455.88 rows=795227 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''literatur'':*'::tsquery)
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=9.726..9.742 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=1234
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=9.719..9.720 rows=1 loops=1)
                            Buffers: shared hit=1234
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.428..9.701 rows=51 loops=1)
                                  Buffers: shared hit=1234
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.001..0.008 rows=51 loops=1)
              ->  Result  (cost=1.16..801.00 rows=39992 width=24) (actual time=0.016..0.016 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.013..0.014 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.001..0.006 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..801.00 rows=39992 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 1.989 ms
Execution Time: 9.878 ms
```

**F4** `q=urban&state=CA`: 7 statement(s) sent; statement 2 ran in 8.0 ms under EXPLAIN.

```
Limit  (cost=1024928.88..1024929.01 rows=51 width=24) (actual time=7.821..7.852 rows=51 loops=1)
  Buffers: shared hit=642
  ->  Sort  (cost=1024928.88..1025129.94 rows=80426 width=24) (actual time=7.818..7.836 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 28kB
        Buffers: shared hit=642
        ->  Append  (cost=1020233.89..1022245.70 rows=80426 width=24) (actual time=7.708..7.793 rows=51 loops=1)
              Buffers: shared hit=642
              CTE Recent
                ->  Limit  (cost=0.43..5703.90 rows=51 width=24) (actual time=0.196..7.471 rows=51 loops=1)
                      Buffers: shared hit=642
                      ->  Subquery Scan on a  (cost=0.43..44957.19 rows=402 width=24) (actual time=0.195..7.458 rows=51 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''urban'':*'::tsquery) AND (a."Status" = 0) AND ((a."LocationState")::text = 'CA'::text))
                            Rows Removed by Filter: 5318
                            Buffers: shared hit=642
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1213) (actual time=0.051..5.167 rows=5369 loops=1)
                                  Buffers: shared hit=642
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1213) (actual time=0.050..4.254 rows=5369 loops=1)
                                        Buffers: shared hit=642
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=6511.83..1014528.82 rows=80375 width=24) (never executed)
                      Recheck Cond: (("SearchWords" @@ '''urban'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND (("LocationState")::text = 'CA'::text))
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..6491.74 rows=801988 width=0) (never executed)
                            Index Cond: ("SearchWords" @@ '''urban'':*'::tsquery)
              ->  Result  (cost=1.16..2.18 rows=51 width=24) (actual time=7.706..7.738 rows=51 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=642
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=7.694..7.696 rows=1 loops=1)
                            Buffers: shared hit=642
                            ->  CTE Scan on "Recent"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.201..7.667 rows=51 loops=1)
                                  Buffers: shared hit=642
                    ->  CTE Scan on "Recent" r  (cost=1.16..2.18 rows=51 width=24) (actual time=0.001..0.015 rows=51 loops=1)
              ->  Result  (cost=1.16..1608.66 rows=80375 width=24) (actual time=0.031..0.032 rows=0 loops=1)
                    One-Time Filter: ($3 < 51)
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=1.15..1.16 rows=1 width=8) (actual time=0.027..0.028 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..1.02 rows=51 width=0) (actual time=0.001..0.012 rows=51 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=1.16..1608.66 rows=80375 width=24) (never executed)
Planning:
  Buffers: shared hit=2
Planning Time: 4.155 ms
Execution Time: 7.998 ms
```

**F5** `q=contact&state=WY`: 7 statement(s) sent; statement 2 ran in 106.2 ms under EXPLAIN.

```
Limit  (cost=92067.06..92067.19 rows=51 width=24) (actual time=106.059..106.084 rows=51 loops=1)
  Buffers: shared hit=18119
  ->  Sort  (cost=92067.06..92070.24 rows=1270 width=24) (actual time=106.056..106.073 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: top-N heapsort  Memory: 32kB
        Buffers: shared hit=18119
        ->  Append  (cost=91992.79..92024.69 rows=1270 width=24) (actual time=77.158..105.435 rows=1217 loops=1)
              Buffers: shared hit=18119
              CTE Recent
                ->  Limit  (cost=0.43..44957.19 rows=6 width=24) (actual time=10.738..69.157 rows=12 loops=1)
                      Buffers: shared hit=6003
                      ->  Subquery Scan on a  (cost=0.43..44957.19 rows=6 width=24) (actual time=10.736..69.149 rows=12 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''contact'':*'::tsquery) AND (a."Status" = 0) AND ((a."LocationState")::text = 'WY'::text))
                            Rows Removed by Filter: 49988
                            Buffers: shared hit=6003
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1213) (actual time=0.037..49.006 rows=50000 loops=1)
                                  Buffers: shared hit=6003
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1213) (actual time=0.037..40.567 rows=50000 loops=1)
                                        Buffers: shared hit=6003
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=457.03..47035.45 rows=1264 width=24) (actual time=7.848..34.874 rows=1217 loops=1)
                      Recheck Cond: ((("LocationState")::text = 'WY'::text) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''contact'':*'::tsquery))
                      Rows Removed by Filter: 10889
                      Heap Blocks: exact=12025
                      Buffers: shared hit=12116
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_City"  (cost=0.00..456.72 rows=12821 width=0) (actual time=2.974..2.974 rows=12106 loops=1)
                            Index Cond: (("LocationState")::text = 'WY'::text)
                            Buffers: shared hit=91
              ->  Result  (cost=0.15..0.27 rows=6 width=24) (actual time=69.283..69.286 rows=0 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=6003
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=0.14..0.15 rows=1 width=8) (actual time=69.277..69.279 rows=1 loops=1)
                            Buffers: shared hit=6003
                            ->  CTE Scan on "Recent"  (cost=0.00..0.12 rows=6 width=0) (actual time=10.746..69.234 rows=12 loops=1)
                                  Buffers: shared hit=6003
                    ->  CTE Scan on "Recent" r  (cost=0.15..0.27 rows=6 width=24) (never executed)
              ->  Result  (cost=0.15..25.43 rows=1264 width=24) (actual time=7.870..35.911 rows=1217 loops=1)
                    One-Time Filter: ($3 < 51)
                    Buffers: shared hit=12116
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=0.14..0.15 rows=1 width=8) (actual time=0.010..0.011 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.12 rows=6 width=0) (actual time=0.001..0.004 rows=12 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.15..25.43 rows=1264 width=24) (actual time=7.853..35.583 rows=1217 loops=1)
                          Buffers: shared hit=12116
Planning:
  Buffers: shared hit=2
Planning Time: 2.960 ms
Execution Time: 106.204 ms
```

**F6** `q=beside&state=AL&city=Town 18`: 7 statement(s) sent; statement 2 ran in 38.7 ms under EXPLAIN.

```
Limit  (cost=47365.50..47365.62 rows=51 width=24) (actual time=38.633..38.646 rows=36 loops=1)
  Buffers: shared hit=6394
  ->  Sort  (cost=47365.50..47365.63 rows=54 width=24) (actual time=38.631..38.640 rows=36 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 27kB
        Buffers: shared hit=6394
        ->  Append  (cost=47362.56..47363.94 rows=54 width=24) (actual time=37.991..38.622 rows=36 loops=1)
              Buffers: shared hit=6394
              CTE Recent
                ->  Limit  (cost=0.43..45207.19 rows=1 width=24) (actual time=37.826..37.827 rows=0 loops=1)
                      Buffers: shared hit=6003
                      ->  Subquery Scan on a  (cost=0.43..45207.19 rows=1 width=24) (actual time=37.825..37.826 rows=0 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''besid'':*'::tsquery) AND (a."Status" = 0) AND ((a."LocationState")::text = 'AL'::text) AND (lower((a."LocationCity")::text) = 'town 18'::text))
                            Rows Removed by Filter: 50000
                            Buffers: shared hit=6003
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1005) (actual time=0.025..26.110 rows=50000 loops=1)
                                  Buffers: shared hit=6003
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1005) (actual time=0.025..21.259 rows=50000 loops=1)
                                        Buffers: shared hit=6003
              CTE Matched
                ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=21.97..2155.33 rows=53 width=24) (actual time=0.143..0.747 rows=36 loops=1)
                      Recheck Cond: ((("LocationState")::text = 'AL'::text) AND (lower(("LocationCity")::text) = 'town 18'::text) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                      Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''besid'':*'::tsquery))
                      Rows Removed by Filter: 349
                      Heap Blocks: exact=385
                      Buffers: shared hit=391
                      ->  Bitmap Index Scan on "IX_Artifacts_Search_City"  (cost=0.00..21.96 rows=540 width=0) (actual time=0.083..0.083 rows=385 loops=1)
                            Index Cond: ((("LocationState")::text = 'AL'::text) AND (lower(("LocationCity")::text) = 'town 18'::text))
                            Buffers: shared hit=6
              ->  Result  (cost=0.04..0.06 rows=1 width=24) (actual time=37.839..37.841 rows=0 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=6003
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=0.02..0.03 rows=1 width=8) (actual time=37.832..37.833 rows=1 loops=1)
                            Buffers: shared hit=6003
                            ->  CTE Scan on "Recent"  (cost=0.00..0.02 rows=1 width=0) (actual time=37.828..37.828 rows=0 loops=1)
                                  Buffers: shared hit=6003
                    ->  CTE Scan on "Recent" r  (cost=0.04..0.06 rows=1 width=24) (never executed)
              ->  Result  (cost=0.04..1.09 rows=53 width=24) (actual time=0.150..0.771 rows=36 loops=1)
                    One-Time Filter: ($3 < 51)
                    Buffers: shared hit=391
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=0.02..0.03 rows=1 width=8) (actual time=0.002..0.003 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.02 rows=1 width=0) (actual time=0.001..0.001 rows=0 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.04..1.09 rows=53 width=24) (actual time=0.144..0.759 rows=36 loops=1)
                          Buffers: shared hit=391
Planning:
  Buffers: shared hit=2
Planning Time: 1.771 ms
Execution Time: 38.713 ms
```

**F7** `q=literature&zip=10031`: 7 statement(s) sent; statement 2 ran in 30.2 ms under EXPLAIN.

```
Limit  (cost=45654.49..45654.54 rows=18 width=24) (actual time=30.114..30.124 rows=24 loops=1)
  Buffers: shared hit=6195
  ->  Sort  (cost=45654.49..45654.54 rows=18 width=24) (actual time=30.112..30.119 rows=24 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 26kB
        Buffers: shared hit=6195
        ->  Append  (cost=45653.63..45654.12 rows=18 width=24) (actual time=29.813..30.108 rows=24 loops=1)
              Buffers: shared hit=6195
              CTE Recent
                ->  Limit  (cost=0.43..44957.19 rows=1 width=24) (actual time=29.756..29.757 rows=0 loops=1)
                      Buffers: shared hit=6003
                      ->  Subquery Scan on a  (cost=0.43..44957.19 rows=1 width=24) (actual time=29.755..29.756 rows=0 loops=1)
                            Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''literatur'':*'::tsquery) AND (a."Status" = 0) AND ((a."LocationZip")::text = '10031'::text))
                            Rows Removed by Filter: 50000
                            Buffers: shared hit=6003
                            ->  Limit  (cost=0.43..43957.19 rows=50000 width=1204) (actual time=0.023..21.004 rows=50000 loops=1)
                                  Buffers: shared hit=6003
                                  ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1204) (actual time=0.023..17.272 rows=50000 loops=1)
                                        Buffers: shared hit=6003
              CTE Matched
                ->  Index Scan using "IX_Artifacts_Search_Zip" on "Artifacts" a_1  (cost=0.56..696.40 rows=17 width=24) (actual time=0.039..0.318 rows=24 loops=1)
                      Index Cond: (("LocationZip")::text = '10031'::text)
                      Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''literatur'':*'::tsquery))
                      Rows Removed by Filter: 163
                      Buffers: shared hit=192
              ->  Result  (cost=0.04..0.06 rows=1 width=24) (actual time=29.765..29.767 rows=0 loops=1)
                    One-Time Filter: ($2 = 51)
                    Buffers: shared hit=6003
                    InitPlan 3 (returns $2)
                      ->  Aggregate  (cost=0.02..0.03 rows=1 width=8) (actual time=29.762..29.763 rows=1 loops=1)
                            Buffers: shared hit=6003
                            ->  CTE Scan on "Recent"  (cost=0.00..0.02 rows=1 width=0) (actual time=29.758..29.758 rows=0 loops=1)
                                  Buffers: shared hit=6003
                    ->  CTE Scan on "Recent" r  (cost=0.04..0.06 rows=1 width=24) (never executed)
              ->  Result  (cost=0.04..0.38 rows=17 width=24) (actual time=0.045..0.334 rows=24 loops=1)
                    One-Time Filter: ($3 < 51)
                    Buffers: shared hit=192
                    InitPlan 4 (returns $3)
                      ->  Aggregate  (cost=0.02..0.03 rows=1 width=8) (actual time=0.002..0.003 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.02 rows=1 width=0) (actual time=0.001..0.001 rows=0 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.04..0.38 rows=17 width=24) (actual time=0.040..0.325 rows=24 loops=1)
                          Buffers: shared hit=192
Planning:
  Buffers: shared hit=2
Planning Time: 2.616 ms
Execution Time: 30.181 ms
```

**F8** `q=urban&valueUnit=USD&valueMin=10&valueMax=500`: 7 statement(s) sent; statement 2 ran in 2.7 ms under EXPLAIN.

```
Limit  (cost=0.86..3373.89 rows=51 width=24) (actual time=0.070..2.706 rows=51 loops=1)
  Buffers: shared hit=1233
  ->  Nested Loop Semi Join  (cost=0.86..11139107.65 rows=168423 width=24) (actual time=0.069..2.696 rows=51 loops=1)
        Buffers: shared hit=1233
        ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts" a  (cost=0.43..7691486.82 rows=801986 width=24) (actual time=0.029..1.399 rows=254 loops=1)
              Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''urban'':*'::tsquery))
              Rows Removed by Filter: 2165
              Buffers: shared hit=294
        ->  Index Scan using "IX_ArtifactValues_ArtifactId" on "ArtifactValues" v  (cost=0.43..4.30 rows=1 width=16) (actual time=0.005..0.005 rows=0 loops=254)
              Index Cond: ("ArtifactId" = a."Id")
              Filter: (("Amount" >= '10'::numeric) AND ("Amount" <= '500'::numeric) AND (("Currency")::text = 'USD'::text))
              Rows Removed by Filter: 1
              Buffers: shared hit=939
Planning:
  Buffers: shared hit=33
Planning Time: 1.106 ms
Execution Time: 2.739 ms
```

**F9** `q=mountains&timeFrom=2026-05-01T00:00:00Z&timeTo=2026-05-31T23:59:59Z`: 7 statement(s) sent; statement 2 ran in 40295.0 ms under EXPLAIN.

```
Limit  (cost=0.86..9513.47 rows=51 width=24) (actual time=38966.673..40294.865 rows=51 loops=1)
  Buffers: shared hit=576611 read=191288
  ->  Nested Loop Semi Join  (cost=0.86..10500238.41 rows=56295 width=24) (actual time=38966.671..40294.741 rows=51 loops=1)
        Buffers: shared hit=576611 read=191288
        ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts" a  (cost=0.43..7358625.21 rows=798458 width=24) (actual time=0.025..38491.152 rows=170029 loops=1)
              Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''mountain'':*'::tsquery))
              Rows Removed by Filter: 1555803
              Buffers: shared hit=16103 read=191247
        ->  Index Scan using "IX_TimePeriods_ArtifactId" on "TimePeriods" t  (cost=0.43..3.93 rows=1 width=16) (actual time=0.009..0.009 rows=0 loops=170029)
              Index Cond: ("ArtifactId" = a."Id")
              Filter: (("Start" <= '2026-05-31 23:59:59+00'::timestamp with time zone) AND ("End" >= '2026-05-01 00:00:00+00'::timestamp with time zone))
              Rows Removed by Filter: 0
              Buffers: shared hit=560508 read=41
Planning:
  Buffers: shared hit=33
Planning Time: 1.346 ms
Execution Time: 40294.965 ms
```

**M1** `q=contact&category=goods&state=CA&valueUnit=USD&valueMin=10&valueMax=500&timeFrom=2026-05-01T00:00:00Z&timeTo=2026-05-31T23:59:59Z`: 7 statement(s) sent; statement 2 ran in 12263.6 ms under EXPLAIN.

```
Limit  (cost=885456.69..885456.82 rows=51 width=24) (actual time=12263.377..12263.452 rows=51 loops=1)
  Buffers: shared hit=4424 read=362865, temp read=527 written=527
  ->  Sort  (cost=885456.69..885458.98 rows=915 width=24) (actual time=12263.374..12263.411 rows=51 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: top-N heapsort  Memory: 30kB
        Buffers: shared hit=4424 read=362865, temp read=527 written=527
        ->  Append  (cost=885403.12..885426.16 rows=915 width=24) (actual time=8474.797..12262.766 rows=157 loops=1)
              Buffers: shared hit=4424 read=362865, temp read=527 written=527
              CTE Recent
                ->  Limit  (cost=1.29..46799.73 rows=7 width=24) (actual time=479.352..479.372 rows=0 loops=1)
                      Buffers: shared hit=2894 read=4169
                      ->  Nested Loop Semi Join  (cost=1.29..46799.73 rows=7 width=24) (actual time=479.351..479.371 rows=0 loops=1)
                            Buffers: shared hit=2894 read=4169
                            ->  Nested Loop Semi Join  (cost=0.86..46765.87 rows=64 width=40) (actual time=9.491..462.432 rows=59 loops=1)
                                  Buffers: shared hit=2790 read=4080
                                  ->  Subquery Scan on a  (cost=0.43..45082.19 rows=199 width=24) (actual time=9.153..367.487 rows=232 loops=1)
                                        Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''contact'':*'::tsquery) AND (a."Status" = 0) AND ((a."Category")::text = 'goods'::text) AND ((a."LocationState")::text = 'CA'::text))
                                        Rows Removed by Filter: 49768
                                        Buffers: shared hit=2293 read=3710
                                        ->  Limit  (cost=0.43..43957.19 rows=50000 width=1138) (actual time=1.723..347.559 rows=50000 loops=1)
                                              Buffers: shared hit=2293 read=3710
                                              ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1138) (actual time=1.722..341.185 rows=50000 loops=1)
                                                    Buffers: shared hit=2293 read=3710
                                  ->  Index Scan using "IX_ArtifactValues_ArtifactId" on "ArtifactValues" v  (cost=0.43..8.46 rows=1 width=16) (actual time=0.405..0.405 rows=0 loops=232)
                                        Index Cond: ("ArtifactId" = a."Id")
                                        Filter: (("Amount" >= '10'::numeric) AND ("Amount" <= '500'::numeric) AND (("Currency")::text = 'USD'::text))
                                        Rows Removed by Filter: 1
                                        Buffers: shared hit=497 read=370
                            ->  Index Scan using "IX_TimePeriods_ArtifactId" on "TimePeriods" t  (cost=0.43..0.53 rows=1 width=16) (actual time=0.283..0.283 rows=0 loops=59)
                                  Index Cond: ("ArtifactId" = v."ArtifactId")
                                  Filter: (("Start" <= '2026-05-31 23:59:59+00'::timestamp with time zone) AND ("End" >= '2026-05-01 00:00:00+00'::timestamp with time zone))
                                  Rows Removed by Filter: 0
                                  Buffers: shared hit=104 read=89
              CTE Matched
                ->  Nested Loop Semi Join  (cost=100991.26..838603.22 rows=908 width=24) (actual time=7995.411..11781.954 rows=157 loops=1)
                      Join Filter: (a_1."Id" = v_1."ArtifactId")
                      Buffers: shared hit=1530 read=358696, temp read=527 written=527
                      ->  Hash Semi Join  (cost=100990.83..826139.76 rows=2811 width=40) (actual time=7730.588..11018.286 rows=705 loops=1)
                            Hash Cond: (a_1."Id" = t_1."ArtifactId")
                            Buffers: shared hit=117 read=357470, temp read=527 written=527
                            ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=15749.39..736851.40 rows=39867 width=24) (actual time=281.316..10307.692 rows=40078 loops=1)
                                  Recheck Cond: ((("LocationState")::text = 'CA'::text) AND (("Category")::text = 'goods'::text) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                                  Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''contact'':*'::tsquery))
                                  Rows Removed by Filter: 360740
                                  Heap Blocks: exact=326701
                                  Buffers: shared hit=51 read=329517
                                  ->  Bitmap Index Scan on "IX_Artifacts_Search_State_Category"  (cost=0.00..15739.43 rows=404287 width=0) (actual time=156.846..156.846 rows=400888 loops=1)
                                        Index Cond: ((("LocationState")::text = 'CA'::text) AND (("Category")::text = 'goods'::text))
                                        Buffers: shared read=2867
                            ->  Hash  (cost=72986.29..72986.29 rows=704972 width=16) (actual time=544.650..544.651 rows=190467 loops=1)
                                  Buckets: 1048576  Batches: 2  Memory Usage: 12657kB
                                  Buffers: shared hit=66 read=27953, temp written=418
                                  ->  Seq Scan on "TimePeriods" t_1  (cost=0.00..72986.29 rows=704972 width=16) (actual time=316.492..494.962 rows=190467 loops=1)
                                        Filter: (("Start" <= '2026-05-31 23:59:59+00'::timestamp with time zone) AND ("End" >= '2026-05-01 00:00:00+00'::timestamp with time zone))
                                        Rows Removed by Filter: 2807352
                                        Buffers: shared hit=66 read=27953
                      ->  Index Scan using "IX_ArtifactValues_ArtifactId" on "ArtifactValues" v_1  (cost=0.43..4.42 rows=1 width=16) (actual time=1.067..1.067 rows=0 loops=705)
                            Index Cond: ("ArtifactId" = t_1."ArtifactId")
                            Filter: (("Amount" >= '10'::numeric) AND ("Amount" <= '500'::numeric) AND (("Currency")::text = 'USD'::text))
                            Rows Removed by Filter: 1
                            Buffers: shared hit=1413 read=1226
              ->  Result  (cost=0.17..0.31 rows=7 width=24) (actual time=479.363..479.365 rows=0 loops=1)
                    One-Time Filter: ($5 = 51)
                    Buffers: shared hit=2894 read=4169
                    InitPlan 3 (returns $5)
                      ->  Aggregate  (cost=0.16..0.17 rows=1 width=8) (actual time=479.358..479.359 rows=1 loops=1)
                            Buffers: shared hit=2894 read=4169
                            ->  CTE Scan on "Recent"  (cost=0.00..0.14 rows=7 width=0) (actual time=479.354..479.354 rows=0 loops=1)
                                  Buffers: shared hit=2894 read=4169
                    ->  CTE Scan on "Recent" r  (cost=0.17..0.31 rows=7 width=24) (never executed)
              ->  Result  (cost=0.17..18.33 rows=908 width=24) (actual time=7995.430..11783.182 rows=157 loops=1)
                    One-Time Filter: ($6 < 51)
                    Buffers: shared hit=1530 read=358696, temp read=527 written=527
                    InitPlan 4 (returns $6)
                      ->  Aggregate  (cost=0.16..0.17 rows=1 width=8) (actual time=0.003..0.003 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.14 rows=7 width=0) (actual time=0.001..0.001 rows=0 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.17..18.33 rows=908 width=24) (actual time=7995.421..11782.851 rows=157 loops=1)
                          Buffers: shared hit=1530 read=358696, temp read=527 written=527
Planning:
  Buffers: shared hit=82
Planning Time: 2.021 ms
Execution Time: 12263.630 ms
```

**M2** `q=mountains&category=services&state=TX&valueUnit=USD&valueMin=10&valueMax=500&timeFrom=2026-05-01T00:00:00Z&timeTo=2026-05-31T23:59:59Z`: 7 statement(s) sent; statement 2 ran in 365.7 ms under EXPLAIN.

```
Limit  (cost=354833.29..354833.41 rows=51 width=24) (actual time=365.586..365.616 rows=31 loops=1)
  Buffers: shared hit=112777 read=2
  ->  Sort  (cost=354833.29..354833.76 rows=188 width=24) (actual time=365.584..365.607 rows=31 loops=1)
        Sort Key: r."CreatedAt" DESC, r."Id" DESC
        Sort Method: quicksort  Memory: 27kB
        Buffers: shared hit=112777 read=2
        ->  Append  (cost=354822.28..354827.01 rows=188 width=24) (actual time=254.733..365.548 rows=31 loops=1)
              Buffers: shared hit=112777 read=2
              CTE Recent
                ->  Limit  (cost=1.29..45435.95 rows=1 width=24) (actual time=48.670..48.679 rows=0 loops=1)
                      Buffers: shared hit=6282 read=2
                      ->  Nested Loop Semi Join  (cost=1.29..45435.95 rows=1 width=24) (actual time=48.670..48.677 rows=0 loops=1)
                            Buffers: shared hit=6282 read=2
                            ->  Nested Loop Semi Join  (cost=0.86..45429.08 rows=13 width=40) (actual time=3.543..48.531 rows=16 loops=1)
                                  Buffers: shared hit=6226 read=2
                                  ->  Subquery Scan on a  (cost=0.43..45082.19 rows=41 width=24) (actual time=0.199..46.765 rows=61 loops=1)
                                        Filter: ((a."DeletedAt" IS NULL) AND ((a."OwnerParticipantId")::text <> '<caller>'::text) AND (a."SearchWords" @@ '''mountain'':*'::tsquery) AND (a."Status" = 0) AND ((a."Category")::text = 'services'::text) AND ((a."LocationState")::text = 'TX'::text))
                                        Rows Removed by Filter: 49939
                                        Buffers: shared hit=6003
                                        ->  Limit  (cost=0.43..43957.19 rows=50000 width=1138) (actual time=0.024..32.115 rows=50000 loops=1)
                                              Buffers: shared hit=6003
                                              ->  Index Scan using "IX_Artifacts_Search_Newest" on "Artifacts"  (cost=0.43..7103834.82 rows=8080480 width=1138) (actual time=0.024..25.820 rows=50000 loops=1)
                                                    Buffers: shared hit=6003
                                  ->  Index Scan using "IX_ArtifactValues_ArtifactId" on "ArtifactValues" v  (cost=0.43..8.46 rows=1 width=16) (actual time=0.027..0.027 rows=0 loops=61)
                                        Index Cond: ("ArtifactId" = a."Id")
                                        Filter: (("Amount" >= '10'::numeric) AND ("Amount" <= '500'::numeric) AND (("Currency")::text = 'USD'::text))
                                        Rows Removed by Filter: 0
                                        Buffers: shared hit=223 read=2
                            ->  Index Scan using "IX_TimePeriods_ArtifactId" on "TimePeriods" t  (cost=0.43..0.53 rows=1 width=16) (actual time=0.007..0.007 rows=0 loops=16)
                                  Index Cond: ("ArtifactId" = v."ArtifactId")
                                  Filter: (("Start" <= '2026-05-31 23:59:59+00'::timestamp with time zone) AND ("End" >= '2026-05-01 00:00:00+00'::timestamp with time zone))
                                  Rows Removed by Filter: 0
                                  Buffers: shared hit=56
              CTE Matched
                ->  Nested Loop Semi Join  (cost=3231.87..309386.29 rows=187 width=24) (actual time=206.033..316.703 rows=31 loops=1)
                      Join Filter: (a_1."Id" = v_1."ArtifactId")
                      Buffers: shared hit=106495
                      ->  Nested Loop Semi Join  (cost=3231.43..306827.98 rows=577 width=40) (actual time=206.001..314.747 rows=170 loops=1)
                            Buffers: shared hit=105857
                            ->  Bitmap Heap Scan on "Artifacts" a_1  (cost=3231.00..250370.04 rows=8186 width=24) (actual time=50.122..256.061 rows=8256 loops=1)
                                  Recheck Cond: ((("LocationState")::text = 'TX'::text) AND (("Category")::text = 'services'::text) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
                                  Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND ("SearchWords" @@ '''mountain'':*'::tsquery))
                                  Rows Removed by Filter: 73090
                                  Heap Blocks: exact=78055
                                  Buffers: shared hit=78640
                                  ->  Bitmap Index Scan on "IX_Artifacts_Search_State_Category"  (cost=0.00..3228.96 rows=82840 width=0) (actual time=22.929..22.929 rows=81346 loops=1)
                                        Index Cond: ((("LocationState")::text = 'TX'::text) AND (("Category")::text = 'services'::text))
                                        Buffers: shared hit=585
                            ->  Index Scan using "IX_TimePeriods_ArtifactId" on "TimePeriods" t_1  (cost=0.43..6.90 rows=1 width=16) (actual time=0.006..0.006 rows=0 loops=8256)
                                  Index Cond: ("ArtifactId" = a_1."Id")
                                  Filter: (("Start" <= '2026-05-31 23:59:59+00'::timestamp with time zone) AND ("End" >= '2026-05-01 00:00:00+00'::timestamp with time zone))
                                  Rows Removed by Filter: 0
                                  Buffers: shared hit=27217
                      ->  Index Scan using "IX_ArtifactValues_ArtifactId" on "ArtifactValues" v_1  (cost=0.43..4.42 rows=1 width=16) (actual time=0.010..0.010 rows=0 loops=170)
                            Index Cond: ("ArtifactId" = t_1."ArtifactId")
                            Filter: (("Amount" >= '10'::numeric) AND ("Amount" <= '500'::numeric) AND (("Currency")::text = 'USD'::text))
                            Rows Removed by Filter: 1
                            Buffers: shared hit=638
              ->  Result  (cost=0.04..0.06 rows=1 width=24) (actual time=48.683..48.686 rows=0 loops=1)
                    One-Time Filter: ($6 = 51)
                    Buffers: shared hit=6282 read=2
                    InitPlan 3 (returns $6)
                      ->  Aggregate  (cost=0.02..0.03 rows=1 width=8) (actual time=48.678..48.679 rows=1 loops=1)
                            Buffers: shared hit=6282 read=2
                            ->  CTE Scan on "Recent"  (cost=0.00..0.02 rows=1 width=0) (actual time=48.673..48.673 rows=0 loops=1)
                                  Buffers: shared hit=6282 read=2
                    ->  CTE Scan on "Recent" r  (cost=0.04..0.06 rows=1 width=24) (never executed)
              ->  Result  (cost=0.04..3.78 rows=187 width=24) (actual time=206.047..316.823 rows=31 loops=1)
                    One-Time Filter: ($7 < 51)
                    Buffers: shared hit=106495
                    InitPlan 4 (returns $7)
                      ->  Aggregate  (cost=0.02..0.03 rows=1 width=8) (actual time=0.003..0.004 rows=1 loops=1)
                            ->  CTE Scan on "Recent" "Recent_1"  (cost=0.00..0.02 rows=1 width=0) (actual time=0.001..0.002 rows=0 loops=1)
                    ->  CTE Scan on "Matched" m  (cost=0.04..3.78 rows=187 width=24) (actual time=206.039..316.776 rows=31 loops=1)
                          Buffers: shared hit=106495
Planning:
  Buffers: shared hit=82
Planning Time: 2.814 ms
Execution Time: 365.734 ms
```

**B1** `q=tribes&sort=best`: 7 statement(s) sent; statement 2 ran in 34.0 ms under EXPLAIN.

```
Limit  (cost=33604.25..33604.38 rows=51 width=32) (actual time=33.883..33.900 rows=51 loops=1)
  Buffers: shared hit=8001
  ->  Sort  (cost=33604.25..33625.12 rows=8350 width=32) (actual time=33.880..33.887 rows=51 loops=1)
        Sort Key: ((round((ts_rank('{0.1,0.2,0.4,1}'::real[], a."SearchWords", '''tribe'''::tsquery, 0) * '1000000'::double precision)))::bigint) DESC, a."CreatedAt" DESC, a."Id" DESC
        Sort Method: top-N heapsort  Memory: 31kB
        Buffers: shared hit=8001
        ->  Bitmap Heap Scan on "Artifacts" a  (cost=2275.75..33325.68 rows=8350 width=32) (actual time=10.352..30.498 rows=8032 loops=1)
              Recheck Cond: (("SearchWords" @@ '''tribe'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
              Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
              Heap Blocks: exact=7993
              Buffers: shared hit=8001
              ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2273.67 rows=8350 width=0) (actual time=7.539..7.540 rows=8032 loops=1)
                    Index Cond: ("SearchWords" @@ '''tribe'':*'::tsquery)
                    Buffers: shared hit=8
Planning:
  Buffers: shared hit=1
Planning Time: 1.460 ms
Execution Time: 33.966 ms
```

**B2** `q=blade&sort=best`: 7 statement(s) sent; statement 2 ran in 254.6 ms under EXPLAIN.

```
Limit  (cost=114745.82..114745.95 rows=51 width=32) (actual time=254.209..254.225 rows=51 loops=1)
  Buffers: shared hit=31576
  ->  Sort  (cost=114745.82..114827.84 rows=32807 width=32) (actual time=254.203..254.210 rows=51 loops=1)
        Sort Key: ((round((ts_rank('{0.1,0.2,0.4,1}'::real[], a."SearchWords", '''blade'''::tsquery, 0) * '1000000'::double precision)))::bigint) DESC, a."CreatedAt" DESC, a."Id" DESC
        Sort Method: top-N heapsort  Memory: 31kB
        Buffers: shared hit=31576
        ->  Bitmap Heap Scan on "Artifacts" a  (cost=2410.60..113651.31 rows=32807 width=32) (actual time=110.657..234.071 rows=32071 loops=1)
              Recheck Cond: (("SearchWords" @@ '''blade'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
              Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
              Rows Removed by Filter: 1
              Heap Blocks: exact=31559
              Buffers: shared hit=31576
              ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2402.40 rows=32807 width=0) (actual time=76.799..76.800 rows=32108 loops=1)
                    Index Cond: ("SearchWords" @@ '''blade'':*'::tsquery)
                    Buffers: shared hit=17
Planning:
  Buffers: shared hit=1
Planning Time: 2.904 ms
Execution Time: 254.564 ms
```

**B3** `q=experimental&sort=best&cursor=(page 20)`: 7 statement(s) sent; statement 2 ran in 202.0 ms under EXPLAIN.

```
Limit  (cost=108867.74..108867.87 rows=51 width=32) (actual time=201.873..201.892 rows=51 loops=1)
  Buffers: shared hit=31371
  ->  Sort  (cost=108867.74..108893.60 rows=10343 width=32) (actual time=201.870..201.878 rows=51 loops=1)
        Sort Key: ((round((ts_rank('{0.1,0.2,0.4,1}'::real[], a."SearchWords", '''experiment'''::tsquery, 0) * '1000000'::double precision)))::bigint) DESC, a."CreatedAt" DESC, a."Id" DESC
        Sort Method: top-N heapsort  Memory: 31kB
        Buffers: shared hit=31371
        ->  Bitmap Heap Scan on "Artifacts" a  (cost=2397.73..108522.68 rows=10343 width=32) (actual time=58.261..183.385 rows=30919 loops=1)
              Recheck Cond: (("SearchWords" @@ '''experiment'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
              Filter: ((("OwnerParticipantId")::text <> '<caller>'::text) AND (ROW((round((ts_rank('{0.1,0.2,0.4,1}'::real[], "SearchWords", '''experiment'''::tsquery, 0) * '1000000'::double precision)))::bigint, "CreatedAt", "Id") < ROW('607927'::bigint, '2026-08-29 15:29:08.2608+00'::timestamp with time zone, '0cc67837-4e3e-43bc-aa2d-8d2f812fde2e'::uuid)))
              Rows Removed by Filter: 950
              Heap Blocks: exact=31354
              Buffers: shared hit=31371
              ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2395.14 rows=31029 width=0) (actual time=44.124..44.125 rows=31869 loops=1)
                    Index Cond: ("SearchWords" @@ '''experiment'':*'::tsquery)
                    Buffers: shared hit=17
Planning:
  Buffers: shared hit=1
Planning Time: 1.996 ms
Execution Time: 201.984 ms
```

**B4** `q=pleasure&sort=best`: 7 statement(s) sent; statement 2 ran in 311.2 ms under EXPLAIN.

```
Limit  (cost=251426.19..251426.32 rows=51 width=32) (actual time=311.162..311.179 rows=51 loops=1)
  Buffers: shared hit=76379
  ->  Sort  (cost=251426.19..251631.70 rows=82205 width=32) (actual time=311.160..311.167 rows=51 loops=1)
        Sort Key: ((round((ts_rank('{0.1,0.2,0.4,1}'::real[], a."SearchWords", '''pleasur'''::tsquery, 0) * '1000000'::double precision)))::bigint) DESC, a."CreatedAt" DESC, a."Id" DESC
        Sort Method: top-N heapsort  Memory: 31kB
        Buffers: shared hit=76379
        ->  Bitmap Heap Scan on "Artifacts" a  (cost=2686.52..248683.66 rows=82205 width=32) (actual time=96.080..281.708 rows=79537 loops=1)
              Recheck Cond: (("SearchWords" @@ '''pleasur'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
              Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
              Rows Removed by Filter: 2
              Heap Blocks: exact=76348
              Buffers: shared hit=76379
              ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..2665.97 rows=82205 width=0) (actual time=68.296..68.298 rows=79548 loops=1)
                    Index Cond: ("SearchWords" @@ '''pleasur'':*'::tsquery)
                    Buffers: shared hit=31
Planning:
  Buffers: shared hit=1
Planning Time: 1.047 ms
Execution Time: 311.231 ms
```

**B5** `q=crowd&sort=best`: 7 statement(s) sent; statement 2 ran in 15034.8 ms under EXPLAIN.

```
Limit  (cost=742081.48..742081.60 rows=51 width=32) (actual time=15019.497..15023.389 rows=51 loops=1)
  Buffers: shared hit=46 read=327194
  ->  Sort  (cost=742081.48..743094.97 rows=405397 width=32) (actual time=15019.493..15023.373 rows=51 loops=1)
        Sort Key: ((round((ts_rank('{0.1,0.2,0.4,1}'::real[], a."SearchWords", '''crowd'''::tsquery, 0) * '1000000'::double precision)))::bigint) DESC, a."CreatedAt" DESC, a."Id" DESC
        Sort Method: top-N heapsort  Memory: 31kB
        Buffers: shared hit=46 read=327194
        ->  Bitmap Heap Scan on "Artifacts" a  (cost=4487.05..728556.57 rows=405397 width=32) (actual time=1517.240..14450.147 rows=400905 loops=1)
              Recheck Cond: (("SearchWords" @@ '''crowd'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
              Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
              Rows Removed by Filter: 5
              Heap Blocks: exact=327138
              Buffers: shared hit=46 read=327194
              ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..4385.70 rows=405398 width=0) (actual time=1096.207..1100.075 rows=401010 loops=1)
                    Index Cond: ("SearchWords" @@ '''crowd'':*'::tsquery)
                    Buffers: shared hit=2 read=100
Planning:
  Buffers: shared hit=1
Planning Time: 1.701 ms
Execution Time: 15034.845 ms
```

**B6** `q=mountains&sort=best`: 7 statement(s) sent; statement 2 ran in 32237.7 ms under EXPLAIN.

```
Limit  (cost=1034258.92..1034259.05 rows=51 width=32) (actual time=32219.777..32219.799 rows=51 loops=1)
  Buffers: shared hit=1 read=533691
  ->  Sort  (cost=1034258.92..1036255.07 rows=798458 width=32) (actual time=32219.772..32219.783 rows=51 loops=1)
        Sort Key: ((round((ts_rank('{0.1,0.2,0.4,1}'::real[], a."SearchWords", '''mountain'''::tsquery, 0) * '1000000'::double precision)))::bigint) DESC, a."CreatedAt" DESC, a."Id" DESC
        Sort Method: top-N heapsort  Memory: 31kB
        Buffers: shared hit=1 read=533691
        ->  Bitmap Heap Scan on "Artifacts" a  (cost=6672.82..1007620.67 rows=798458 width=32) (actual time=1851.262..30990.424 rows=787356 loops=1)
              Recheck Cond: (("SearchWords" @@ '''mountain'':*'::tsquery) AND ("DeletedAt" IS NULL) AND ("Status" = 0))
              Rows Removed by Index Recheck: 2634459
              Filter: (("OwnerParticipantId")::text <> '<caller>'::text)
              Rows Removed by Filter: 100
              Heap Blocks: exact=267993 lossy=265522
              Buffers: shared hit=1 read=533691
              ->  Bitmap Index Scan on "IX_Artifacts_Search_Words"  (cost=0.00..6473.20 rows=798459 width=0) (actual time=1626.937..1626.939 rows=660701 loops=1)
                    Index Cond: ("SearchWords" @@ '''mountain'':*'::tsquery)
                    Buffers: shared hit=1 read=176
Planning:
  Buffers: shared hit=1
Planning Time: 2.046 ms
Execution Time: 32237.668 ms
```

## 5. Sizes and build times (spec §13.8 item 5)

| What | Bytes |
|------|------:|
| Artifacts (table) | 7,205,289,984 |
| Artifacts (table, with its large values and indexes) | 10,238,582,784 |
| index 1: IX_Artifacts_Search_Words | 552,632,320 |
| index 2: IX_Artifacts_Search_Newest | 323,993,600 |
| index 3: IX_Artifacts_Search_State_Category | 474,284,032 |
| index 4: IX_Artifacts_Search_Zip | 396,771,328 |
| index 5: IX_Artifacts_Search_City | 459,964,416 |
| index 6: IX_Artifacts_Search_Intent | 400,490,496 |
| index 7: IX_Artifacts_Search_Stale | 8,192 |
| database | 19,146,849,303 |

| Step of the fill | Time |
|------------------|-----:|
| fill: the rows of the five tables, in creation order | 0:22:45 |
| column: SearchWords (the word list) | 1:55:54 |
| primary key: PK_Artifacts | 31,971 ms |
| primary key: PK_ArtifactValues | 5,641 ms |
| primary key: PK_EntityProperties | 32,090 ms |
| primary key: PK_SubjectEntities | 11,626 ms |
| primary key: PK_TimePeriods | 1,485 ms |
| index: IX_ArtifactValues_ArtifactId | 6,665 ms |
| index: IX_Artifacts_OwnerParticipantId | 0:01:12 |
| index: IX_EntityProperties_SubjectEntityId | 29,280 ms |
| index: IX_SubjectEntities_ArtifactId | 11,081 ms |
| index: IX_TimePeriods_ArtifactId | 2,320 ms |
| index 1: IX_Artifacts_Search_Words | 0:02:28 |
| index 2: IX_Artifacts_Search_Newest | 9,653 ms |
| index 3: IX_Artifacts_Search_State_Category | 23,845 ms |
| index 4: IX_Artifacts_Search_Zip | 17,623 ms |
| index 5: IX_Artifacts_Search_City | 24,113 ms |
| index 6: IX_Artifacts_Search_Intent | 14,333 ms |
| index 7: IX_Artifacts_Search_Stale | 3,466 ms |
| foreign key: FK_ArtifactValues_Artifacts_ArtifactId | 9,394 ms |
| foreign key: FK_EntityProperties_SubjectEntities_SubjectEntityId | 15,986 ms |
| foreign key: FK_SubjectEntities_Artifacts_ArtifactId | 12,210 ms |
| foreign key: FK_TimePeriods_Artifacts_ArtifactId | 8,869 ms |
| vacuum and analyze: Artifacts | 20,334 ms |
| vacuum and analyze: SubjectEntities | 2,161 ms |
| vacuum and analyze: EntityProperties | 1,034 ms |
| vacuum and analyze: ArtifactValues | 919 ms |
| vacuum and analyze: TimePeriods | 209 ms |
| vacuum and analyze: Participants | 8 ms |
| vacuum and analyze: ApiKeyCredentials | 5 ms |
| The whole make | 2:27:45 |

## 7. The writes on the filled table (spec §13.8 item 7; no pass mark)

| Write | Calls | Failed | First ms | Median ms | 95th percentile ms | Slowest ms |
|-------|------:|-------:|---------:|----------:|-------------------:|-----------:|
| listing create | 200 | 0 | 1866.0 | 78.1 | 145.6 | 1866.0 |
| owner edit | 200 | 0 | 342.1 | 70.9 | 144.6 | 513.2 |
| offer write | 200 | 0 | 201.8 | 22.5 | 50.1 | 201.8 |
| offer write, listing at the caps | 20 | 0 | 24.9 | 24.8 | 39.8 | 40.1 |
| edit of the text, listing at the caps | 20 | 0 | 232.5 | 165.8 | 212.9 | 232.5 |
| pause, listing at the caps | 20 | 0 | 50.5 | 33.7 | 48.4 | 50.5 |
| refill of one listing, listing at the caps | 20 | 0 | 443.6 | 130.6 | 318.6 | 443.6 |

The listing at the caps: SearchNames (cap 5,000) 5,000; SearchDescriptions (cap 20,000) 20,000; SearchProperties (cap 20,000) 20,000; SearchWords (bytes) 64,146.

## Notes on what was measured

- The indexes were built once by `CREATE INDEX` on the filled table, so they are packed, and the word index's list of pending entries is empty. A live table's indexes carry the slack and the pending entries of years of writes; the times here do not include them.
- The engine runs its own search warm-up and refill pass when it starts (spec §9.4, §10.2); they are part of the engine, not of the proof. The tool makes no warm-up call of its own beyond the one call refused before the database (section 3).
- The plans of section 4 were read after the timed run, so on a warm cache: their times and reads show the plan's shape, not a cold call.
- A call refused at the time limit (422) is timed at about the limit: its time is a lower bound of what the search would have taken.
- The refill's time is the whole pass for one stale listing: its round reads and its end counts as well as the listing's write.

## 8. What this proof is

This is a local proof, for one caller at a time, on one machine. The hosted check at this size joins the load test of the growth step that reaches it (HLS X6); the peak with many callers at once is the load test's.
