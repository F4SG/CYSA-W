import os,time
from datetime import datetime
from subprocess import TimeoutExpired
from typing import Annotated, Literal
from uuid import UUID
from fastapi import APIRouter,Depends,HTTPException
from pydantic import BaseModel,ConfigDict,Field,StringConstraints
from app.auth import read_access,require_roles
from .almacen import Almacen,EstadoInvalido
from .generar import evaluar_propuesta, generar_manual, generar_propuesta
from .reproduccion import abrir_sumo, config_reproduccion


class PlanManual(BaseModel):
    model_config = ConfigDict(extra='forbid')
    verde_ns: float = Field(strict=True, allow_inf_nan=False)
    verde_eo: float = Field(strict=True, allow_inf_nan=False)


class Propuesta(BaseModel):
    model_config = ConfigDict(extra='forbid')
    desde: datetime | None = None
    hasta: datetime | None = None


Cantidad = Annotated[int, Field(strict=True, ge=0, le=3000)]


class PropuestaPanel(PlanManual):
    nombre: Annotated[str, StringConstraints(strip_whitespace=True, min_length=3, max_length=80)]
    norte: Cantidad
    sur: Cantidad
    este: Cantidad
    oeste: Cantidad
    minutos: int = Field(strict=True, ge=1, le=30)
    primero: Literal['NS','EO']


class Decision(BaseModel):
    model_config=ConfigDict(extra='forbid')
    solicitud_id:UUID
    accion:Literal['autorizar','rechazar']
    motivo:str=Field(min_length=5,max_length=1000)

def mfa_operador(claims=Depends(require_roles('operador'))):
    now=time.time();auth=claims.get('auth_time');amr=claims.get('amr',[])
    if not isinstance(auth,(int,float)) or isinstance(auth,bool) or not -5<=now-auth<=300:
        raise HTTPException(403,'Vuelve a autenticarte con MFA; evidencia de cinco minutos requerida')
    if not (isinstance(amr,list) and all(isinstance(x,str) for x in amr) and set(amr)&{'otp','mfa','hwk'} or claims.get('acr')=='2'):
        raise HTTPException(403,'Se requiere MFA de Keycloak; una sesión solo con contraseña no autoriza')
    return claims

def evaluar_solicitud(generar, *args):
    try:
        return generar(*args)
    except ValueError as error:
        raise HTTPException(422, str(error)) from None
    except TimeoutExpired:
        raise HTTPException(503, 'SUMO excedió el tiempo de simulación. Vuelve a intentarlo.') from None
    except (OSError, ImportError):
        raise HTTPException(503, 'SUMO no está disponible en esta instalación.') from None


def router(store=None):
    store=store or Almacen()
    r=APIRouter(prefix='/api/operacion',tags=['Operación semafórica S2'])
    def habilitado():
        if os.environ.get('CYSA_CONTROL_ENABLED')!='true':raise HTTPException(503,'Habilita el banco S2 siguiendo controlador/INTEGRACION.md')
    @r.get('/planes',dependencies=[Depends(habilitado),Depends(read_access)])
    def listado():return {'items':store.listar()}
    @r.post('/planes/manual', status_code=201, dependencies=[Depends(habilitado)])
    def crear_manual(d: PlanManual, claims=Depends(read_access)):
        return evaluar_solicitud(generar_manual, store, {'NS': d.verde_ns, 'EO': d.verde_eo}, claims['sub'])

    @r.post('/planes/propuestas', status_code=201, dependencies=[Depends(habilitado)])
    def crear_propuesta(d: Propuesta, claims=Depends(read_access)):
        return evaluar_solicitud(generar_propuesta, store, claims['sub'], d.desde, d.hasta)

    @r.post('/planes', status_code=201, dependencies=[Depends(habilitado)])
    def evaluar_desde_panel(d: PropuestaPanel, claims=Depends(read_access)):
        demanda = {'N': d.norte, 'S': d.sur, 'E': d.este, 'W': d.oeste}
        verdes = {'NS': d.verde_ns, 'EO': d.verde_eo}
        return evaluar_solicitud(evaluar_propuesta, store, claims['sub'], d.nombre, demanda,
                                 d.minutos, verdes, d.primero)

    @r.get('/planes/{id}',dependencies=[Depends(habilitado),Depends(read_access)])
    def obtener(id:UUID):
        p=store.obtener(id)
        if not p:raise HTTPException(404,'Plan inexistente')
        disponible = p.get('origen', {}).get('fuente') == 'propuesta-panel' and all(
            config_reproduccion(id, caso).is_file() for caso in ('fijo', 'propuesta'))
        return {**p, 'sumo_reproduccion_disponible': disponible}
    @r.post('/planes/{id}/sumo/{caso}', status_code=202, dependencies=[Depends(habilitado),Depends(read_access)])
    def reproducir_sumo(id: UUID, caso: Literal['fijo', 'propuesta']):
        plan = store.obtener(id)
        if not plan or plan['origen'].get('fuente') != 'propuesta-panel':
            raise HTTPException(404, 'No se encontró la evaluación de esta propuesta.')
        config = config_reproduccion(id, caso)
        if not config.is_file():
            raise HTTPException(404, 'No hay una corrida guardada para este plan. Vuelve a evaluar la propuesta.')
        try:
            proceso = abrir_sumo(config, plan['validacion']['semilla'])
        except (OSError, ImportError):
            raise HTTPException(503, 'SUMO-GUI no se pudo iniciar en el equipo que ejecuta CYSA.') from None
        try:
            proceso.wait(timeout=0.5)
        except TimeoutExpired:
            return {'abierto': True}
        raise HTTPException(503, 'SUMO-GUI se cerró antes de cargar la corrida.')

    @r.get('/planes/{id}/auditoria',dependencies=[Depends(habilitado),Depends(read_access)])
    def auditoria(id:UUID):return store.auditoria(id)
    @r.post('/planes/{id}/decisiones',dependencies=[Depends(habilitado)])
    def decidir(id:UUID,d:Decision,claims=Depends(mfa_operador)):
        if d.solicitud_id.int==0 or len(d.motivo.strip())<5:raise HTTPException(400,'Solicitud o motivo inválido')
        try:
            store.decidir(id,d.solicitud_id,d.accion,d.motivo.strip(),claims['sub'],
                dict(auth_time=claims['auth_time'],amr=claims.get('amr',[]),acr=claims.get('acr')))
            return store.obtener(id)
        except KeyError:raise HTTPException(404,'Plan inexistente') from None
        except EstadoInvalido as e:raise HTTPException(409,str(e)) from None
    return r
