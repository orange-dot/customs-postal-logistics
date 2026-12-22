FROM nginx:1.27-alpine
# CPL_SIMULATION_CONTROL_TOKEN has no default: nginx refuses to start without it.
ENV NGINX_ENVSUBST_FILTER=^CPL_ \
    CPL_CENTER_URL=http://127.0.0.1:18081 \
    CPL_PLANT_URL=http://127.0.0.1:18080
COPY dist/ /usr/share/nginx/html/
COPY nginx.conf.template /etc/nginx/templates/default.conf.template
