# syntax=docker/dockerfile:1
FROM node:18-alpine AS build
WORKDIR /web

COPY src/WcsDemo.Web/package.json src/WcsDemo.Web/package-lock.json ./
RUN npm ci

COPY src/WcsDemo.Web/ ./
RUN npm run build

FROM nginx:1.27-alpine AS runtime
COPY docker/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /web/dist /usr/share/nginx/html

EXPOSE 80
