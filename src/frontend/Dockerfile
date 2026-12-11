# syntax=docker/dockerfile:1
# Web client (ADR-0016). Build context is src/frontend (see docker-compose.yml).

FROM node:26-alpine AS build
WORKDIR /web

# Dependencies first for layer caching; the lockfile pins every version.
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund

COPY . .
RUN npm run build

# Non-root nginx (user nginx, listens on 8080), like the Host image's non-root 'app' user.
FROM nginxinc/nginx-unprivileged:1.30-alpine AS runtime

COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY security-headers.conf /etc/nginx/snippets/security-headers.conf
COPY --from=build /web/dist /usr/share/nginx/html

EXPOSE 8080
