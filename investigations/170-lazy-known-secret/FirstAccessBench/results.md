Samples: 192; timed out: 0; processors: 4

### Injected latency per request: 0 ms

| strategy | min threads | prewarm | N | samples | startup fetch (Build) ms | first fetch done ms | max reader ms | p50 reader ms | pool threads after |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|
| eager | default | no | 1 | 3 | 169 | – | 0.8 | 0.8 | 3.0 |
| eager | default | no | 4 | 3 | 170 | – | 1.2 | 1.2 | 4.0 |
| eager | default | no | 8 | 3 | 148 | – | 0.9 | 0.9 | 4.0 |
| eager | default | no | 16 | 3 | 161 | – | 1.2 | 1.2 | 4.0 |
| eager | default | no | 32 | 3 | 168 | – | 1.2 | 1.1 | 4.0 |
| eager | default | no | 64 | 3 | 168 | – | 1.2 | 1.1 | 4.0 |
| eager | default | no | 128 | 3 | 157 | – | 1.3 | 1.3 | 4.0 |
| eager | default | no | 256 | 3 | 170 | – | 1.3 | 1.1 | 4.0 |
| lock | default | no | 1 | 3 | – | 166 | 168 | 168 | 4.0 |
| lock | default | no | 4 | 3 | – | 168 | 171 | 171 | 5.0 |
| lock | default | no | 8 | 3 | – | 3,561 | 3,565 | 3,565 | 9.0 |
| lock | default | no | 16 | 3 | – | 11,067 | 11,071 | 11,070 | 17.0 |
| lock | default | no | 32 | 3 | – | 26,588 | 26,591 | 26,591 | 33.0 |
| lock | default | no | 64 | 3 | – | 54,121 | 54,128 | 54,127 | 65.0 |
| locktaskrun | default | no | 1 | 3 | – | 156 | 158 | 158 | 4.0 |
| locktaskrun | default | no | 4 | 3 | – | 175 | 177 | 177 | 5.0 |
| locktaskrun | default | no | 8 | 3 | – | 3,553 | 3,555 | 3,555 | 9.0 |
| locktaskrun | default | no | 16 | 3 | – | 11,051 | 11,054 | 11,054 | 17.0 |
| locktaskrun | default | no | 32 | 3 | – | 25,582 | 25,586 | 25,586 | 33.0 |
| locktaskrun | default | no | 64 | 3 | – | 53,618 | 53,622 | 53,621 | 65.0 |
| sharedtask | default | no | 1 | 3 | – | 197 | 200 | 200 | 4.0 |
| sharedtask | default | no | 4 | 3 | – | 154 | 157 | 157 | 7.0 |
| sharedtask | default | no | 8 | 3 | – | 191 | 194 | 194 | 11.0 |
| sharedtask | default | no | 16 | 3 | – | 424 | 427 | 426 | 17.0 |
| sharedtask | default | no | 32 | 3 | – | 2,336 | 2,340 | 2,339 | 33.0 |
| sharedtask | default | no | 64 | 3 | – | 9,837 | 9,841 | 9,840 | 65.0 |
| sharedtask | default | no | 128 | 3 | – | 25,890 | 25,898 | 25,895 | 129 |
| sharedtask | default | no | 256 | 3 | – | 57,918 | 57,927 | 57,923 | 257 |
| lock | 24 | no | 16 | 3 | – | 201 | 204 | 204 | 19.0 |
| lock | 72 | no | 64 | 3 | – | 186 | 191 | 190 | 67.0 |
| lock | 264 | no | 256 | 3 | – | 195 | 204 | 201 | 259 |

### Injected latency per request: 100 ms

| strategy | min threads | prewarm | N | samples | startup fetch (Build) ms | first fetch done ms | max reader ms | p50 reader ms | pool threads after |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|
| eager | default | no | 1 | 3 | 253 | – | 0.9 | 0.9 | 3.0 |
| eager | default | no | 4 | 3 | 265 | – | 1.3 | 1.3 | 4.0 |
| eager | default | no | 8 | 3 | 256 | – | 1.4 | 1.4 | 4.0 |
| eager | default | no | 16 | 3 | 241 | – | 1.3 | 1.2 | 4.0 |
| eager | default | no | 32 | 3 | 256 | – | 1.6 | 1.5 | 4.0 |
| eager | default | no | 64 | 3 | 284 | – | 1.6 | 1.2 | 4.0 |
| eager | default | no | 128 | 3 | 250 | – | 1.3 | 1.2 | 4.0 |
| eager | default | no | 256 | 3 | 252 | – | 1.2 | 1.1 | 4.0 |
| lock | default | no | 1 | 3 | – | 270 | 272 | 272 | 4.0 |
| lock | default | no | 4 | 3 | – | 264 | 267 | 267 | 5.0 |
| lock | default | no | 8 | 3 | – | 3,554 | 3,560 | 3,557 | 9.0 |
| lock | default | no | 16 | 3 | – | 11,054 | 11,058 | 11,058 | 17.0 |
| lock | default | no | 32 | 3 | – | 25,592 | 25,597 | 25,597 | 33.0 |
| lock | default | no | 64 | 3 | – | 53,608 | 53,622 | 53,620 | 65.0 |
| locktaskrun | default | no | 1 | 3 | – | 271 | 274 | 274 | 4.0 |
| locktaskrun | default | no | 4 | 3 | – | 280 | 284 | 283 | 5.0 |
| locktaskrun | default | no | 8 | 3 | – | 4,046 | 4,049 | 4,049 | 9.0 |
| locktaskrun | default | no | 16 | 3 | – | 11,071 | 11,075 | 11,075 | 17.0 |
| locktaskrun | default | no | 32 | 3 | – | 25,084 | 25,091 | 25,090 | 33.0 |
| locktaskrun | default | no | 64 | 3 | – | 54,602 | 54,606 | 54,605 | 65.0 |
| sharedtask | default | no | 1 | 3 | – | 275 | 286 | 286 | 4.0 |
| sharedtask | default | no | 4 | 3 | – | 266 | 269 | 268 | 7.0 |
| sharedtask | default | no | 8 | 3 | – | 277 | 280 | 280 | 11.0 |
| sharedtask | default | no | 16 | 3 | – | 436 | 441 | 439 | 17.0 |
| sharedtask | default | no | 32 | 3 | – | 2,347 | 2,350 | 2,350 | 33.0 |
| sharedtask | default | no | 64 | 3 | – | 9,825 | 9,829 | 9,828 | 65.0 |
| sharedtask | default | no | 128 | 3 | – | 25,860 | 25,866 | 25,864 | 129 |
| sharedtask | default | no | 256 | 3 | – | 57,935 | 57,943 | 57,940 | 257 |
| lock | 24 | no | 16 | 3 | – | 265 | 269 | 268 | 19.0 |
| lock | 72 | no | 64 | 3 | – | 244 | 248 | 247 | 67.0 |
| lock | 264 | no | 256 | 3 | – | 246 | 255 | 252 | 259 |
| eager | default | yes | 1 | 3 | 244 | – | 0.9 | 0.9 | 3.0 |
| lock | default | yes | 1 | 3 | – | 120 | 123 | 123 | 4.0 |

