# Router

An HTTP-like router with parameters, middleware and asynchronous handlers. It serves requests from memory,
so it runs on every Lua without a network library.

- `src/http` holds requests, responses, routes and the router.
- `src/middleware` runs before and after the handlers, here for logging and authentication.
- `src/handlers` answers the requests, one class per route.
- `src/storage` keeps notes and users. Every access takes a little time and is awaited.
- `src/support` holds JSON, URL decoding and a scheduler with a simulated clock.

Run it with `nebra run`.
