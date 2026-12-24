\ json.fs -- a JSON library for ash. json-parse builds a tree of
\ nodes out of a document, accessors walk it, and json. / json-write
\ put it back on the terminal indented or compact. Load it ahead of
\ your own code:
\
\     ./ash examples/json.fs yourcode.fs
\
\ (the demo at the bottom runs as the file loads -- delete it if you
\ want the library alone). Run it by itself to watch the words work:
\
\     ./ash examples/json.fs
\
\ The API:
\
\   json-parse  ( a u -- node )     parse, or throw json-malformed
\   json-type   ( node -- t )       json-null .. json-object, or
\                                   json-none for a missing node (0)
\   json-null? json-bool? json-number? json-string? json-array?
\   json-object?                ( node -- f )   false for 0
\   json>bool   ( node -- f )
\   json>number ( node -- a u )     the number as it was written
\   json>int    ( node -- n )       integers only; ash has no floats
\   json>string ( node -- a u )     escapes already resolved
\   json-count  ( node -- u )       elements, or members; 0 for a leaf
\   json[]      ( node u -- node )  u-th element or member value, 0
\                                   past the end
\   json-key    ( node u -- a u )   u-th member's name, 0 0 past the
\                                   end
\   json-at     ( node a u -- node ) member by name, 0 if absent
\   json.       ( node -- )         write indented, no trailing cr
\   json-write  ( node -- )         write compact
\   json-indent                     spaces per level, a value: 2
\   json-errpos                     offset the parse gave up at
\
\ Nodes and decoded strings live in two fixed buffers that json-parse
\ clears, so one document is live at a time and json>string spans go
\ stale at the next parse -- copy out what you mean to keep.
\
\ Numbers keep the text they came in as: -42 and 3.14159 and 1e9 all
\ round-trip, json>int converts the ones that are integers, and the
\ rest stay readable through json>number. Strings decode on the way
\ in -- \n and friends become their bytes, \uXXXX becomes UTF-8, a
\ surrogate pair becomes one character and a lone one U+FFFD -- and
\ re-escape on the way out, so a parse-then-write cycle is faithful.

\ ---- configuration: define any of these first to override ----

[defined] json-max-nodes 0= [if]  512 constant json-max-nodes [then]
[defined] json-text-size 0= [if] 8192 constant json-text-size [then]
[defined] json-max-depth 0= [if]   64 constant json-max-depth [then]

\ throw codes sit below -4095, clear of every range the standard
\ reserves, so catch tells them apart from -2 and the rest

-4096 constant json-malformed    \ the document does not parse
-4097 constant json-overflow     \ out of nodes, text, or depth
-4098 constant json-wrong-type   \ accessor applied to the wrong node

-1 constant json-none
 0 constant json-null
 1 constant json-bool
 2 constant json-number
 3 constant json-string
 4 constant json-array
 5 constant json-object

2 value json-indent

\ ---- storage ----
\
\ a node is four cells: type, two payload cells, and the link to the
\ next sibling. Arrays hang their elements off the first payload
\ cell and count them in the second; objects hang a name, value,
\ name, value chain and count the pairs. Strings and numbers point
\ their two cells at a span of decoded text.

json-max-nodes 4 * cells buffer: json-nodes
json-nodes json-max-nodes 4 * cells + constant json-node-limit
json-text-size buffer: json-text
json-text json-text-size + constant json-text-limit

variable json-top
variable json-text-top
variable json-errpos

: jn>a    ( node -- a ) cell+ ;
: jn>b    ( node -- a ) 2 cells + ;
: jn>next ( node -- a ) 3 cells + ;

: jalloc ( -- node )
  json-top @ dup 4 cells +
  dup json-node-limit u> if json-overflow throw then json-top ! ;

: jmake ( a b type -- node )
  jalloc >r r@ !  r@ jn>b !  r@ jn>a !  0 r@ jn>next !  r> ;

: jtext, ( c -- )
  json-text-top @ dup json-text-limit u< 0= if json-overflow throw then
  tuck c! 1+ json-text-top ! ;

\ ---- the source being parsed ----

variable jsrc
variable jpos
variable jend
variable jdepth

: jend? ( -- f ) jpos @ jend @ >= ;
: jch   ( -- c ) jend? if 0 else jpos @ c@ then ;   \ 0 stands for eof
: jnext ( -- )   1 jpos +! ;
: jbad  ( -- )   jpos @ jsrc @ - json-errpos ! json-malformed throw ;

: jws?  ( c -- f ) dup 9 = over 10 = or over 13 = or swap bl = or ;
: jskip ( -- ) begin jch jws? while jnext repeat ;
: jtake ( c -- ) jch <> if jbad then jnext ;        \ consume or throw

: jdeeper ( -- )
  1 jdepth +! jdepth @ json-max-depth > if json-overflow throw then ;

\ ---- strings ----

: jdigit? ( c -- f ) [char] 0 [char] 9 1+ within ;

: jhex ( c -- n )
  dup [char] 0 [char] 9 1+ within if [char] 0 - exit then
  dup [char] a [char] f 1+ within if [char] a - 10 + exit then
  dup [char] A [char] F 1+ within if [char] A - 10 + exit then
  jbad ;

: j4hex ( -- n ) 0 4 0 do 16 * jch jhex + jnext loop ;

\ a surrogate pair folds into one code point; a surrogate that has
\ no partner becomes U+FFFD, so what comes out is always UTF-8

: jsurrogate ( n -- n' )
  dup 55296 57344 within 0= if exit then
  dup 56320 57344 within if drop 65533 exit then
  jpos @ >r
  jch [char] \ = if jnext jch [char] u = if jnext
    j4hex dup 56320 57344 within if
      r> drop
      swap 55296 - 10 lshift swap 56320 - + 65536 + exit
    then drop
  then then
  r> jpos ! drop 65533 ;

: jutf8, ( n -- )
  dup 128 < if jtext, exit then
  dup 2048 < if
    dup 6 rshift 192 or jtext, 63 and 128 or jtext, exit then
  dup 65536 < if
    dup 12 rshift 224 or jtext,
    dup 6 rshift 63 and 128 or jtext, 63 and 128 or jtext, exit then
  dup 18 rshift 240 or jtext,
  dup 12 rshift 63 and 128 or jtext,
  dup 6 rshift 63 and 128 or jtext, 63 and 128 or jtext, ;

: jescape ( -- )        \ jpos sits on the char after the backslash
  jch jnext
  dup [char] " = if drop [char] " jtext, exit then
  dup [char] \ = if drop [char] \ jtext, exit then
  dup [char] / = if drop [char] / jtext, exit then
  dup [char] b = if drop  8 jtext, exit then
  dup [char] f = if drop 12 jtext, exit then
  dup [char] n = if drop 10 jtext, exit then
  dup [char] r = if drop 13 jtext, exit then
  dup [char] t = if drop  9 jtext, exit then
  [char] u = if j4hex jsurrogate jutf8, exit then
  jbad ;

: jstring ( -- a u )    \ jpos sits on the opening quote
  jnext json-text-top @ >r
  begin jch [char] " <> while
    jch 0= if jbad then
    jch [char] \ = if jnext jescape else jch jtext, jnext then
  repeat jnext
  r> dup json-text-top @ swap - ;

\ ---- numbers: copied out verbatim, checked as they are copied ----

: jdigits ( -- u )
  0 begin jch jdigit? while jch jtext, jnext 1+ repeat ;

: jnumber ( -- node )
  json-text-top @ >r
  jch [char] - = if jch jtext, jnext then
  jdigits 0= if jbad then
  jch [char] . = if
    jch jtext, jnext jdigits 0= if jbad then then
  jch [char] e = jch [char] E = or if
    jch jtext, jnext
    jch dup [char] + = swap [char] - = or if jch jtext, jnext then
    jdigits 0= if jbad then then
  r> dup json-text-top @ swap - json-number jmake ;

\ ---- literals ----

: jlit ( a u -- )
  begin dup while
    over c@ jch <> if jbad then
    jnext swap 1+ swap 1-
  repeat 2drop ;

\ ---- containers ----
\
\ the value parser recurses through arrays and objects before it can
\ be defined: a deferred word ties the knot at the end

defer jvalue ( -- node )

: jappend ( first last count new -- first last count )
  >r 1+ swap ?dup if r@ swap jn>next ! then
  swap ?dup 0= if r@ then swap r> swap ;

: jarray ( -- node )    \ jpos sits on the bracket
  jnext jskip
  jch [char] ] = if jnext 0 0 json-array jmake exit then
  jdeeper
  0 0 0
  begin jvalue jappend jskip jch [char] , = while jnext repeat
  [char] ] jtake
  -1 jdepth +!
  nip json-array jmake ;

: jobject ( -- node )   \ jpos sits on the brace
  jnext jskip
  jch [char] } = if jnext 0 0 json-object jmake exit then
  jdeeper
  0 0 0
  begin
    jskip jch [char] " <> if jbad then
    jstring json-string jmake jappend
    jskip [char] : jtake
    jvalue jappend
    jskip jch [char] , = while jnext
  repeat
  [char] } jtake
  -1 jdepth +!
  nip 2/ json-object jmake ;

:noname ( -- node )
  jskip jch
  dup [char] { = if drop jobject exit then
  dup [char] [ = if drop jarray  exit then
  dup [char] " = if drop jstring json-string jmake exit then
  dup [char] t = if drop s" true"  jlit -1 0 json-bool jmake exit then
  dup [char] f = if drop s" false" jlit  0 0 json-bool jmake exit then
  dup [char] n = if drop s" null"  jlit  0 0 json-null jmake exit then
  dup jdigit? swap [char] - = or if jnumber exit then
  jbad ; is jvalue

: json-parse ( a u -- node )
  json-nodes json-top !  json-text json-text-top !  0 jdepth !
  over jsrc ! over + jend ! jpos !
  jvalue jskip
  jend? 0= if jbad then ;

\ ---- accessors ----

: json-type ( node -- t ) dup if @ else drop json-none then ;

: json-null?   ( node -- f ) json-type json-null   = ;
: json-bool?   ( node -- f ) json-type json-bool   = ;
: json-number? ( node -- f ) json-type json-number = ;
: json-string? ( node -- f ) json-type json-string = ;
: json-array?  ( node -- f ) json-type json-array  = ;
: json-object? ( node -- f ) json-type json-object = ;

: jwant ( node t -- node )
  over json-type <> if json-wrong-type throw then ;
: jspan ( node -- a u ) dup jn>a @ swap jn>b @ ;

: json>bool   ( node -- f )   json-bool   jwant jn>a @ ;
: json>string ( node -- a u ) json-string jwant jspan ;
: json>number ( node -- a u ) json-number jwant jspan ;

variable jneg
variable jbase

: json>int ( node -- n )
  json>number
  over c@ [char] - = dup jneg !
  if swap 1+ swap 1- then
  base @ jbase ! decimal
  0 0 2swap >number
  jbase @ base !
  if json-wrong-type throw then       \ a tail is left: not an integer
  drop                                \ the address
  dup if json-wrong-type throw then   \ wider than a cell
  drop jneg @ if negate then ;

: json-count ( node -- u )
  dup json-type dup json-array = swap json-object = or
  if jn>b @ else drop 0 then ;

: jnth ( first u -- node )   \ u-th link along, 0 if the chain ends
  0 ?do dup 0= if unloop exit then jn>next @ loop ;

: json[] ( node u -- node' )
  over json-object? if 2* 1+ else
    over json-array? 0= if 2drop 0 exit then then
  swap jn>a @ swap jnth ;

: json-key ( node u -- a u )
  over json-object? 0= if 2drop 0 0 exit then
  2* swap jn>a @ swap jnth
  dup 0= if 0 exit then jspan ;

: jsame? ( a1 u1 a2 u2 -- f )
  rot over <> if 2drop drop 0 exit then
  0 ?do
    over c@ over c@ <> if 2drop unloop 0 exit then
    1+ swap 1+ swap
  loop 2drop -1 ;

: json-at ( node a u -- node' )
  rot dup json-object? 0= if drop 2drop 0 exit then
  dup json-count swap jn>a @ swap 0 ?do
    dup jspan 4 pick 4 pick jsame?
    if jn>next @ nip nip unloop exit then
    jn>next @ jn>next @
  loop
  drop 2drop 0 ;

\ ---- output ----

0 value jpretty
variable jlevel

: jnl ( -- ) jpretty if cr jlevel @ json-indent * spaces then ;
: jhex. ( n -- ) dup 10 < if [char] 0 + else 10 - [char] a + then emit ;

: jesc ( c -- )
  dup [char] " = if drop [char] \ emit [char] " emit exit then
  dup [char] \ = if drop [char] \ emit [char] \ emit exit then
  dup  8 = if drop ." \b" exit then
  dup  9 = if drop ." \t" exit then
  dup 10 = if drop ." \n" exit then
  dup 12 = if drop ." \f" exit then
  dup 13 = if drop ." \r" exit then
  dup 32 < if ." \u00" 16 /mod jhex. jhex. exit then
  emit ;

: jescaped ( a u -- ) 0 ?do dup c@ jesc 1+ loop drop ;
: jquoted  ( a u -- ) [char] " emit jescaped [char] " emit ;

defer jwrite ( node -- )

: jwrite-array ( node -- )
  [char] [ emit
  jn>a @ ?dup 0= if [char] ] emit exit then
  1 jlevel +!
  begin
    jnl dup jwrite
    jn>next @ dup while [char] , emit
  repeat drop
  -1 jlevel +! jnl [char] ] emit ;

: jwrite-object ( node -- )
  [char] { emit
  jn>a @ ?dup 0= if [char] } emit exit then
  1 jlevel +!
  begin
    jnl dup jspan jquoted [char] : emit jpretty if space then
    jn>next @ dup jwrite
    jn>next @ dup while [char] , emit
  repeat drop
  -1 jlevel +! jnl [char] } emit ;

:noname ( node -- )
  dup json-type
  dup json-object = if drop jwrite-object exit then
  dup json-array  = if drop jwrite-array  exit then
  dup json-string = if drop jspan jquoted exit then
  dup json-number = if drop jspan type    exit then
  dup json-bool   = if drop jn>a @ if ." true" else ." false" then exit then
  json-null = if drop ." null" exit then
  drop json-wrong-type throw ; is jwrite

: json-write ( node -- )  0 to jpretty 0 jlevel ! jwrite ;
: json.      ( node -- ) -1 to jpretty 0 jlevel ! jwrite ;

\ ---- demo ----

: doc
  s\" {\"name\": \"ash\", \"cells\": 64, \"jit\": true, \"tags\": [\"forth\", \"ans\", {\"nested\": null}], \"empty\": [], \"neg\": -42, \"pi\": 3.14159, \"greet\": \"\\u3053\\u3093\\u306b\\u3061\\u306f\"}" ;

doc json-parse value tree

: .bool ( f -- ) if ." true" else ." false" then ;

: .members ( node -- )
  dup json-count 0 ?do dup i json-key type space loop drop ;

.( indented:) cr
tree json. cr cr

.( compact:) cr
tree json-write cr cr

.( name     ) tree s" name" json-at json>string type cr
.( cells    ) tree s" cells" json-at json>int . cr
.( neg      ) tree s" neg" json-at json>int . cr
.( jit      ) tree s" jit" json-at json>bool .bool cr
.( pi       ) tree s" pi" json-at json>number type .(  -- kept as text) cr
.( greet    ) tree s" greet" json-at json>string type cr
.( tags[1]  ) tree s" tags" json-at 1 json[] json>string type cr
.( tags     ) tree s" tags" json-at json-count . .( elements) cr
.( nested   ) tree s" tags" json-at 2 json[] s" nested" json-at
              json-null? .bool cr
.( absent   ) tree s" nope" json-at . .( -- 0 for a missing member) cr
.( members  ) tree .members cr cr

\ a malformed document throws instead of printing half a tree, and
\ the throw is catchable like any other

: bad s\" {\"oops\": }" json-parse drop ;
' bad catch
.( malformed input threw ) . .( at offset ) json-errpos @ . cr
